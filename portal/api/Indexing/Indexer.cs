using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Indexing;

public sealed record IndexResult(string Repo, int Commits, bool Reset, string? Error);

// Reads new commits from a mirror clone and stores files, versions, properties and references.
public sealed class Indexer(
    IServiceScopeFactory scopes, IOptions<PortalOptions> options, EventHub hub, MetaValidator validator,
    ILogger<Indexer> log)
{
    private readonly PortalOptions _o = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string MirrorDir(string repo) => Path.Combine(_o.DataDir, "repos", repo.ToLowerInvariant() + ".git");

    private Git GitFor(string repo)
    {
        var g = new Git(_o.GitPath, MirrorDir(repo));
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_o.ServiceUser}:{_o.ServiceToken}"));
        g.UseHeader("Authorization: Basic " + basic);
        return g;
    }

    private readonly Dictionary<string, (string Head, List<string> Folders)> _folders = new();

    // Every folder on the branch head of the mirror, except .pdm. Cached until the head moves.
    public async Task<List<string>> Folders(string repo, CancellationToken ct)
    {
        if (!Directory.Exists(MirrorDir(repo))) return new();
        var git = GitFor(repo);
        var head = await git.ResolveRef($"refs/heads/{_o.Branch}", ct);
        if (head == null) return new();
        lock (_folders)
            if (_folders.TryGetValue(repo, out var c) && c.Head == head) return c.Folders;
        var text = await git.Run(ct, "ls-tree", "-r", "-d", "-z", "--name-only", head);
        var list = text.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != ".pdm" && !p.StartsWith(".pdm/", StringComparison.Ordinal)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_folders) _folders[repo] = (head, list);
        return list;
    }

    internal async Task<string?> BlobSha(string repo, string commit, string path, CancellationToken ct)
    {
        var (code, sha, _) = await GitFor(repo).RunRaw(ct, "rev-parse", "--verify", "--quiet", $"{commit}:{path}");
        return code == 0 ? sha.Trim() : null;
    }

    public async Task<List<IndexResult>> RunAll(CancellationToken ct)
    {
        var results = new List<IndexResult>();
        foreach (var repo in _o.Repos) results.Add(await Run(repo, false, ct));
        return results;
    }

    public async Task<IndexResult> Run(string repo, bool fromScratch, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await RunLocked(repo, fromScratch, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Indexing {Repo} failed", repo);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            var st = await db.IndexStates.FindAsync([repo], ct);
            if (st != null) { st.LastError = ex.Message; st.LastRunAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); }
            return new IndexResult(repo, 0, false, ex.Message);
        }
        finally { _gate.Release(); }
    }

    public async Task PurgeDeletion(string repo, string path, string sha, string user, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            if (await db.PurgedDeletions.FindAsync([repo, path, sha], ct) != null) return;
            var file = await db.Files.SingleOrDefaultAsync(f => f.Repo == repo && f.Path == path &&
                f.Deleted && f.DeletedCommit != null && f.DeletedCommit.Sha == sha, ct)
                ?? throw new PortalProblem(404, "That file deletion was not found.");
            db.PurgedDeletions.Add(new PurgedDeletion { Repo = repo, Path = path, CommitSha = sha });
            db.Files.Remove(file);
            ActivityLog.Add(db, "purge", user, repo, "Removed a deleted file from the portal.", number: file.Number, path: path, commit: sha);
            await db.SaveChangesAsync(ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<IndexResult> RunLocked(string repo, bool fromScratch, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var gitea = scope.ServiceProvider.GetRequiredService<GiteaClient>();
        if (!await gitea.RepoExists(repo, ct)) return new IndexResult(repo, 0, false, "repo not found");

        var git = GitFor(repo);
        if (!Directory.Exists(MirrorDir(repo)))
        {
            Directory.CreateDirectory(MirrorDir(repo));
            await git.Run(ct, "init", "--bare", "-q");
            await git.Run(ct, "config", "remote.origin.url", $"{_o.GiteaLocalUrl.TrimEnd('/')}/{_o.Org}/{repo}.git");
        }
        await git.Run(ct, "fetch", "--prune", "--force", "--no-tags", "origin", $"+refs/heads/{_o.Branch}:refs/heads/{_o.Branch}");
        var head = await git.ResolveRef($"refs/heads/{_o.Branch}", ct);
        if (head == null) return new IndexResult(repo, 0, false, null);

        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var state = await db.IndexStates.FindAsync([repo], ct);
        if (state == null)
        {
            state = new IndexState { Repo = repo };
            db.IndexStates.Add(state);
            await db.SaveChangesAsync(ct);
        }

        var reset = fromScratch;
        if (!reset && state.LastSha != null &&
            (await git.ResolveRef(state.LastSha, ct) == null || !await git.IsAncestor(state.LastSha, head, ct)))
        {
            log.LogWarning("History of {Repo} was rewritten, indexing it again from the start", repo);
            reset = true;
        }
        if (reset)
        {
            await Reset(db, repo, ct);
            db.ChangeTracker.Clear();
            state = (await db.IndexStates.FindAsync([repo], ct))!;
        }

        if (state.LastSha == head)
        {
            state.LastRunAt = DateTimeOffset.UtcNow;
            state.LastError = null;
            await db.SaveChangesAsync(ct);
            return new IndexResult(repo, 0, reset, null);
        }

        var commits = await git.Commits(state.LastSha, head, ct);
        var seq = state.LastSeq;
        foreach (var c in commits)
        {
            seq++;
            await IndexCommit(repo, git, c, seq, ct);
        }

        db.ChangeTracker.Clear();
        state = (await db.IndexStates.FindAsync([repo], ct))!;
        state.LastSha = head;
        state.LastSeq = seq;
        state.LastRunAt = DateTimeOffset.UtcNow;
        state.LastError = null;
        await db.SaveChangesAsync(ct);
        if (reset) await RelinkReleases(db, repo, ct);

        if (commits.Count > 0)
            hub.Publish(new PortalEvent("push", repo, commits[^1].Author, null, null,
                $"{commits.Count} new check-in(s)", new { commits = commits.Select(c => c.Sha).ToArray(), head }));
        return new IndexResult(repo, commits.Count, reset, null);
    }

    // Removes everything the indexer made for a repo. Releases, reservations, uploads and activity stay.
    private static async Task Reset(PortalDb db, string repo, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.References.Where(r => r.Version.Repo == repo).ExecuteDeleteAsync(ct);
        await db.Files.Where(f => f.Repo == repo).ExecuteUpdateAsync(s => s.SetProperty(f => f.LatestVersionId, (long?)null), ct);
        await db.Versions.Where(v => v.Repo == repo).ExecuteDeleteAsync(ct);
        await db.Files.Where(f => f.Repo == repo).ExecuteDeleteAsync(ct);
        await db.Commits.Where(c => c.Repo == repo).ExecuteDeleteAsync(ct);
        await db.Settings.Where(s => s.Repo == repo).ExecuteDeleteAsync(ct);
        await db.IndexStates.Where(s => s.Repo == repo).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.LastSha, (string?)null).SetProperty(x => x.LastSeq, 0), ct);
        await tx.CommitAsync(ct);
    }

    // After a rebuild, points releases at the new file rows and puts back the release state.
    private static async Task RelinkReleases(PortalDb db, string repo, CancellationToken ct)
    {
        var releases = await db.Releases.Where(r => r.Repo == repo).OrderBy(r => r.ReleasedAt).ToListAsync(ct);
        foreach (var release in releases)
        {
            var paths = release.DrawingPaths.Append(release.Path).ToArray();
            var seq = await db.Commits.Where(c => c.Repo == repo && c.Sha == release.CommitSha)
                .Select(c => (int?)c.Seq).SingleOrDefaultAsync(ct);
            var versions = await db.Versions.Where(v => v.Repo == repo && paths.Contains(v.Path) && v.Seq <= seq)
                .OrderByDescending(v => v.Seq).Select(v => new { v.Path, v.FileId }).ToListAsync(ct);
            foreach (var path in paths)
            {
                var id = versions.FirstOrDefault(v => v.Path == path)?.FileId;
                var file = await db.Files.Where(f => f.Repo == repo && f.Number == release.Number &&
                    (id != null ? f.Id == id : !f.Deleted && f.Path == path)).FirstOrDefaultAsync(ct);
                if (file == null) continue;
                if (path == release.Path) release.FileId = file.Id;
                var changedAfter = release.RevisedAt != null && await db.Versions.AnyAsync(v =>
                    v.FileId == file.Id && v.Commit.Date > release.RevisedAt, ct);
                file.Revision = release.Revision;
                file.State = release.RevisedAt == null ? FileState.Released : changedAfter ? FileState.WorkInProgress : FileState.Revising;
                file.RevisingBy = file.State == FileState.Revising ? release.RevisedBy : null;
                file.RevisingSince = file.State == FileState.Revising ? release.RevisedAt : null;
                file.RevisingReason = file.State == FileState.Revising ? release.RevisedReason : null;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task IndexCommit(string repo, Git git, CommitInfo c, int seq, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var commit = new IndexedCommit
        {
            Repo = repo, Sha = c.Sha, Seq = seq, ParentSha = c.Parents.FirstOrDefault() ?? "",
            Author = c.Author, AuthorEmail = c.Email, Message = c.Message, Date = c.Date, IndexedAt = DateTimeOffset.UtcNow,
        };
        db.Commits.Add(commit);
        await db.SaveChangesAsync(ct);

        var changes = await git.Changes(c, ct);

        // CAD path -> (status, old path). Meta changes count as a change of their CAD file.
        var touched = new Dictionary<string, (char Status, string? Old)>(StringComparer.Ordinal);
        var deleted = new List<string>();
        var settingsChanged = false;
        foreach (var ch in changes)
        {
            if (ch.Path == VaultPaths.SettingsPath) { settingsChanged = true; continue; }
            if (ch.Path.StartsWith(".pdm/", StringComparison.Ordinal) && !VaultPaths.IsMeta(ch.Path)) continue;
            if (VaultPaths.IsMeta(ch.Path))
            {
                if (ch.Status == 'D') continue;
                var cad = VaultPaths.MetaToCad(ch.Path);
                touched.TryAdd(cad, ('M', null));
                continue;
            }
            if (ch.Status == 'D') { deleted.Add(ch.Path); continue; }
            touched[ch.Path] = (ch.Status == 'R' ? 'R' : ch.Status == 'A' ? 'A' : 'M', ch.OldPath);
            if (ch.Status == 'R' && ch.OldPath != null) touched.Remove(ch.OldPath);
        }

        var specs = new List<string>();
        foreach (var p in touched.Keys)
        {
            specs.Add($"{c.Sha}:{p}");
            specs.Add($"{c.Sha}:{VaultPaths.CadToMeta(p)}");
        }
        if (settingsChanged) specs.Add($"{c.Sha}:{VaultPaths.SettingsPath}");
        specs.Add($"{c.Sha}:{VaultPaths.MetaSchemaPath}");
        var blobs = await git.ReadBlobs(specs, ct);

        if (settingsChanged && blobs.GetValueOrDefault($"{c.Sha}:{VaultPaths.SettingsPath}") is { } sb)
        {
            try
            {
                db.Settings.Add(new RepoSettings { Repo = repo, Seq = seq, CommitSha = c.Sha, Json = JsonDocument.Parse(sb.Data) });
            }
            catch (JsonException ex)
            {
                ActivityLog.Add(db, "warning", c.Author, repo, $"settings.json could not be read: {ex.Message}", commit: c.Sha);
            }
        }

        var schemaBlob = blobs.GetValueOrDefault($"{c.Sha}:{VaultPaths.MetaSchemaPath}");
        Json.Schema.JsonSchema? schema = null;
        if (schemaBlob is { } schb)
        {
            try { schema = validator.Schema(schb.Oid, schb.Data); }
            catch (Exception ex) { log.LogWarning(ex, "Meta schema at {Sha} could not be read", c.Sha); }
        }

        var settings = await NumberService.LatestSettings(db, repo, ct);
        var changedFiles = 0;

        foreach (var (path, (status, old)) in touched)
        {
            var pointerBlob = blobs.GetValueOrDefault($"{c.Sha}:{path}");
            var metaBlob = blobs.GetValueOrDefault($"{c.Sha}:{VaultPaths.CadToMeta(path)}");
            var pointer = pointerBlob is { } pb ? LfsPointer.Parse(pb.Data) : null;
            if (pointer == null && metaBlob == null) continue;

            PdmFile? file = null;
            if (status == 'R' && old != null)
                file = await db.Files.FirstOrDefaultAsync(f => f.Repo == repo && f.Path == old && !f.Deleted, ct);
            file ??= await db.Files.FirstOrDefaultAsync(f => f.Repo == repo && f.Path == path && !f.Deleted, ct);
            var isNew = file == null;
            if (file == null)
            {
                file = new PdmFile { Repo = repo, Path = path, Kind = VaultPaths.KindFromPath(path) };
                db.Files.Add(file);
            }

            MetaInfo? meta = null;
            JsonDocument? metaDoc = null;
            string? metaError = null;
            if (metaBlob is { } mb)
            {
                try
                {
                    metaDoc = JsonDocument.Parse(mb.Data);
                    metaError = MetaValidator.Check(schema, metaDoc.RootElement, path);
                    meta = MetaInfo.Parse(JsonNode.Parse(mb.Data)!);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
                {
                    metaError = "is not valid JSON";
                    metaDoc = null;
                }
                if (metaError != null)
                    ActivityLog.Add(db, "warning", c.Author, repo, $"The data card of {VaultPaths.FileName(path)} {metaError}.",
                        number: meta?.Number, path: path, commit: c.Sha);
            }

            var version = new FileVersion
            {
                File = file, CommitId = commit.Id, Seq = seq, Repo = repo, Path = path,
                Change = isNew ? "A" : status == 'R' ? "R" : "M",
                LfsOid = pointer?.Oid, LfsSize = pointer?.Size,
                MetaBlob = metaBlob?.Oid, Number = meta?.Number, Meta = metaDoc, MetaError = metaError,
            };
            if (meta != null)
                foreach (var r in meta.References)
                    version.References.Add(new FileReference { ChildPath = r.Path, Configuration = r.Configuration, Quantity = r.Quantity });
            db.Versions.Add(version);

            file.Path = path;
            if (meta != null)
            {
                file.Number = meta.Number;
                file.Kind = meta.Kind is "part" or "assembly" or "drawing" ? meta.Kind : VaultPaths.KindFromPath(path);
                file.Properties = JsonDocument.Parse(JsonSerializer.Serialize(meta.Properties));
                file.Description = meta.Description;
            }
            file.Name = VaultPaths.FileName(path);
            file.Description ??= VaultPaths.DescriptionFromName(path, file.Number);
            file.SearchText = VaultPaths.SearchText(file.Number, path,
                meta?.AllValues ?? Enumerable.Empty<string>());
            file.UpdatedAt = c.Date;
            if (file.State == FileState.Revising)
            {
                file.State = FileState.WorkInProgress;
                ActivityLog.Add(db, "revise", c.Author, repo,
                    $"{file.Number ?? file.Name} is back in work after the revise by {file.RevisingBy}.",
                    number: file.Number, path: path, commit: c.Sha);
                file.RevisingBy = null;
                file.RevisingSince = null;
                file.RevisingReason = null;
            }
            await db.SaveChangesAsync(ct);
            file.LatestVersionId = version.Id;
            if (file.Number != null && settings != null && repo == _o.VaultRepo)
                await NumberService.MarkUsed(db, settings, file.Number, file.Id, c.Author, c.Date, ct);
            changedFiles++;
        }

        foreach (var path in deleted)
        {
            var file = await db.Files.FirstOrDefaultAsync(f => f.Repo == repo && f.Path == path && !f.Deleted, ct);
            if (file == null) continue;
            if (await db.PurgedDeletions.FindAsync([repo, path, c.Sha], ct) != null)
            {
                db.Files.Remove(file);
                changedFiles++;
                continue;
            }
            var version = new FileVersion
            {
                FileId = file.Id, CommitId = commit.Id, Seq = seq, Repo = repo, Path = path, Change = "D", Number = file.Number,
            };
            db.Versions.Add(version);
            file.Deleted = true;
            file.DeletedCommitId = commit.Id;
            file.UpdatedAt = c.Date;
            await db.SaveChangesAsync(ct);
            file.LatestVersionId = version.Id;
            changedFiles++;
        }

        var first = c.Message.Split('\n')[0];
        ActivityLog.Add(db, "push", c.Author, repo,
            changedFiles == 0 ? $"{c.Author} checked in: {first}" : $"{c.Author} checked in {changedFiles} {(changedFiles == 1 ? "file" : "files")}: {first}",
            commit: c.Sha);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}

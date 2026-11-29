using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Workflow;

public sealed record HookCheckResult(bool Ok, List<string> Problems);

public sealed class WorkflowService(PortalDb db, GiteaClient gitea, Indexer indexer, EventHub hub, IOptions<PortalOptions> options,
    ILogger<WorkflowService> log)
{
    private readonly PortalOptions _o = options.Value;
    private static readonly ConcurrentDictionary<(string Repo, string Path), byte> PortalDeletions = new();
    private static (string Repo, string Path) DeletionKey(string repo, string path) =>
        (repo.ToLowerInvariant(), path.ToLowerInvariant());

    private IQueryable<PdmFile> Drawings(PdmFile model) => db.Files.Where(f => f.Repo == model.Repo &&
        f.Number == model.Number && f.Kind == "drawing" && !f.Deleted &&
        db.References.Any(r => r.VersionId == f.LatestVersionId && r.ChildPath.ToLower() == model.Path.ToLower()));

    public async Task<string[]> ReleaseDrawings(long fileId, CancellationToken ct)
    {
        var file = await db.Files.FindAsync([fileId], ct) ?? throw new PortalProblem(404, "That file was not found.");
        return file.Kind == "drawing" ? [] : await Drawings(file).OrderBy(f => f.Path).Select(f => f.Path).ToArrayAsync(ct);
    }

    public async Task<Release> Release(string user, long fileId, string? commitSha, string? comment, CancellationToken ct, string? expectedRevision = null, bool exportPending = false,
        bool waitForExports = true)
    {
        if (string.IsNullOrWhiteSpace(comment)) throw new PortalProblem(400, "Add a comment that says what this release is for.");
        var file = await db.Files.FindAsync([fileId], ct) ?? throw new PortalProblem(404, "That file was not found.");
        var requestedSha = commitSha?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(requestedSha) ||
            !await db.Commits.AnyAsync(c => c.Repo == file.Repo && c.Sha == requestedSha, ct))
        {
            var indexed = await indexer.Run(file.Repo, false, ct);
            if (indexed.Error != null) throw new PortalProblem(503, "The portal is waiting to index the CAD check-in.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockRevision(file, ct);
        db.ChangeTracker.Clear();
        file = await db.Files.FindAsync([fileId], ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (expectedRevision != null && !string.IsNullOrEmpty(requestedSha))
        {
            var previous = await db.Releases.Include(r => r.ShopFiles).FirstOrDefaultAsync(r =>
                r.FileId == fileId && r.Revision == expectedRevision && r.CommitSha == requestedSha && r.ReleasedBy == user, ct);
            if (previous != null) return previous;
        }
        if (file.Deleted) throw new PortalProblem(409, "That file was deleted. Restore it first.");
        if (string.IsNullOrEmpty(file.Number)) throw new PortalProblem(409, "This file has no part number, so it cannot be released.");
        if (file.State == FileState.Revising && !string.Equals(file.RevisingBy, user, StringComparison.OrdinalIgnoreCase))
            throw new PortalProblem(409, $"{file.Number} is being revised by {file.RevisingBy}. Check in the changes first.");

        IndexedCommit? commit;
        if (string.IsNullOrWhiteSpace(commitSha))
        {
            commit = await db.Versions.Where(v => v.FileId == fileId).OrderByDescending(v => v.Seq).Select(v => v.Commit).FirstAsync(ct);
        }
        else
        {
            var sha = commitSha.Trim().ToLowerInvariant();
            commit = await db.Commits.FirstOrDefaultAsync(c => c.Repo == file.Repo && c.Sha == sha, ct)
                ?? throw new PortalProblem(exportPending ? 503 : 400, "That check-in is not indexed yet.");
        }
        var version = await db.Versions.Where(v => v.FileId == fileId && v.Seq <= commit.Seq)
            .OrderByDescending(v => v.Seq).FirstOrDefaultAsync(ct);
        if (version == null || version.Change == "D")
            throw new PortalProblem(400, "The file is not in that check-in.");

        var current = await db.Releases.Where(r => r.Repo == file.Repo && r.Number == file.Number && r.RevisedAt == null)
            .OrderByDescending(r => r.ReleasedAt).FirstOrDefaultAsync(ct);
        if (current != null && current.CommitSha == commit.Sha)
            throw new PortalProblem(409, $"Revision {current.Revision} already covers this check-in. Check in your changes first.");
        var settings = await NumberService.LatestSettings(db, file.Repo, ct) ?? VaultSettings.Default(0, 0);
        var last = await db.Releases.Where(r => r.Repo == file.Repo && r.Number == file.Number)
            .OrderByDescending(r => r.ReleasedAt).Select(r => r.Revision).FirstOrDefaultAsync(ct);
        var rev = Revisions.Next(last, settings.RevFirst, settings.RevSkip);
        if (expectedRevision != null && rev != expectedRevision)
            throw new PortalProblem(409, $"The next revision is {rev}. Make the shop package again with that revision.");
        var rules = await db.Settings.AsNoTracking().Where(s => s.Repo == file.Repo)
            .OrderByDescending(s => s.Seq).Select(s => s.Json).FirstOrDefaultAsync(ct);
        ReleaseCard.Check(rules, version, file.Kind, rev);
        if (file.Kind == "drawing" && await db.References.AnyAsync(r => r.VersionId == version.Id &&
            db.Files.Any(f => f.Repo == file.Repo && !f.Deleted && f.Kind != "drawing" && f.Number == file.Number &&
                f.Path.ToLower() == r.ChildPath.ToLower()), ct))
            throw new PortalProblem(409, "Release the model to release its drawing.");
        List<PdmFile> drawings = file.Kind == "drawing" ? [] : await Drawings(file).ToListAsync(ct);
        foreach (var drawing in drawings)
        {
            var saved = await db.Versions.FindAsync([drawing.LatestVersionId!.Value], ct);
            if (saved == null || saved.Seq > commit.Seq || saved.Meta == null ||
                !saved.Meta.RootElement.TryGetProperty("properties", out var props) || props.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !props.TryGetProperty("Revision", out var revision) || revision.ValueKind != System.Text.Json.JsonValueKind.String || revision.GetString() != rev)
                throw new PortalProblem(409, $"Release from the 6147 tab to save {drawing.Name} at revision {rev}.");
            ReleaseCard.Check(rules, saved, drawing.Kind, rev);
        }
        if ((exportPending || drawings.Count > 0) && version.Id != file.LatestVersionId)
            throw new PortalProblem(409, "Get latest before releasing the model and its drawing.");
        var tag = $"release/{file.Number}/{rev}";
        var tagCommit = await gitea.TagCommit(file.Repo, tag, ct);
        if (tagCommit == null)
            await gitea.CreateTag(file.Repo, tag, commit.Sha, $"{file.Number} revision {rev} released by {user}.\n\n{comment.Trim()}", ct);
        else if (tagCommit != commit.Sha)
            throw new PortalProblem(409, $"The tag {tag} points to a different check-in.");

        var now = DateTimeOffset.UtcNow;
        var release = new Release
        {
            FileId = file.Id, Repo = file.Repo, Number = file.Number!, Revision = rev, Comment = comment.Trim(),
            ReleasedBy = user, ReleasedAt = now, CommitSha = commit.Sha, Path = version.Path,
            LfsOid = version.LfsOid, MetaBlob = version.MetaBlob, TagName = tag,
            DrawingPaths = drawings.Select(d => d.Path).Order().ToArray(),
            PackageStatus = exportPending && waitForExports ? "Pending" : null,
        };
        // The new revision replaces the current one, so the Done list only shows the newest.
        var replaced = await db.Releases.Where(r => r.Repo == file.Repo && r.Number == file.Number && r.RevisedAt == null)
            .ToListAsync(ct);
        foreach (var old in replaced)
        {
            old.RevisedBy = user;
            old.RevisedAt = now;
            old.RevisedReason = $"Replaced by rev {rev}";
        }
        db.Releases.Add(release);
        foreach (var member in drawings.Append(file))
        {
            member.State = FileState.Released;
            member.Revision = rev;
            member.RevisingBy = null;
            member.RevisingSince = null;
            member.RevisingReason = null;
        }
        ActivityLog.Add(db, "release", user, file.Repo, $"{user} released {file.Number} revision {rev}: {comment.Trim()}",
            file.Id, file.Number, version.Path, commit.Sha);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        hub.Publish(new PortalEvent("release", file.Repo, user, version.Path, file.Number, $"{file.Number} rev {rev} released",
            new { fileId = file.Id, revision = rev, releaseId = release.Id }));
        return release;
    }

    private Task LockRevision(PdmFile file, CancellationToken ct)
    {
        var key = $"{file.Repo}/{file.Number ?? file.Id.ToString()}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(6147001, hashtext({key}))", ct);
    }

    public async Task Delete(string user, long fileId, long versionId, bool confirmReleased, CancellationToken ct)
    {
        var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fileId, ct)
            ?? throw new PortalProblem(404, "That file was not found.");
        if (file.Deleted) return;
        CheckDeletion(file, versionId, confirmReleased);

        var path = file.Path;
        var repo = file.Repo;
        var checkout = await gitea.LockFile(repo, path, ct);
        try
        {
            if ((await indexer.Run(repo, false, ct)).Error != null)
                throw new PortalProblem(503, "The portal is waiting to index the vault.");

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockRevision(file, ct);
            file = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fileId, ct)
                ?? throw new PortalProblem(404, "That file was not found.");
            if (file.Deleted) return;
            CheckDeletion(file, versionId, confirmReleased);
            if (file.Path != path) throw new PortalProblem(409, "The file moved. Refresh and try again.");

            var version = await db.Versions.AsNoTracking().Include(v => v.Commit).SingleAsync(v => v.Id == versionId, ct);
            var blob = await indexer.BlobSha(repo, version.Commit.Sha, path, ct)
                ?? throw new PortalProblem(409, "The checked-in CAD file could not be found.");
            var files = new List<(string Path, string Sha)> { (path, blob) };
            if (version.MetaBlob != null) files.Add((VaultPaths.CadToMeta(path), version.MetaBlob));
            var key = DeletionKey(repo, path);
            if (!PortalDeletions.TryAdd(key, 0)) throw new PortalProblem(409, "This file is already being deleted.");
            try { await gitea.DeleteFiles(repo, $"Delete {file.Name}", user, $"{user}@{_o.UserEmailDomain}", files, ct); }
            finally { PortalDeletions.TryRemove(key, out _); }
            if ((await indexer.Run(repo, false, ct)).Error != null)
                throw new PortalProblem(503, "The deletion was saved. It will appear in Deleted after the portal indexes it.");
            await tx.CommitAsync(ct);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await gitea.ForceUnlock(repo, checkout, cleanup.Token); }
            catch (Exception ex) { log.LogWarning(ex, "Could not clear the portal checkout after deleting {Repo}/{Path}", repo, path); }
        }
    }

    private void CheckDeletion(PdmFile file, long versionId, bool confirmReleased)
    {
        if (!_o.IsWatched(file.Repo) || VaultPaths.KindFromPath(file.Path) == "other")
            throw new PortalProblem(409, "Only checked-in CAD files can be deleted here.");
        if (file.Path.StartsWith(_o.ArchiveDir.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
            throw new PortalProblem(409, "The Archive is read-only.");
        if (file.State == FileState.Revising)
            throw new PortalProblem(409, "Check in the active revision before deleting this file.");
        if (file.State == FileState.Released && !confirmReleased)
            throw new PortalProblem(409, "This file is released. Refresh and confirm deletion of the released revision.");
        if (file.LatestVersionId != versionId)
            throw new PortalProblem(409, "The file changed. Refresh and review the latest version before deleting it.");
    }

    public async Task<PdmFile> Revise(string user, long fileId, string? reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new PortalProblem(400, "Say why this part needs a change.");
        var file = await db.Files.FindAsync([fileId], ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (file.State != FileState.Released)
            throw new PortalProblem(409, file.State == FileState.Revising
                ? $"{file.Number} is already being revised by {file.RevisingBy}."
                : $"{file.Number ?? file.Name} is not released, so you can just check it out and change it.");
        var rel = await db.Releases.Where(r => r.Repo == file.Repo && (r.FileId == fileId || r.DrawingPaths.Contains(file.Path)))
            .OrderByDescending(r => r.ReleasedAt).FirstOrDefaultAsync(ct);
        var members = rel == null ? [file] : await db.Files.Where(f => f.Repo == file.Repo && !f.Deleted &&
            (f.Id == rel.FileId || rel.DrawingPaths.Contains(f.Path))).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var member in members)
        {
            member.State = FileState.Revising;
            member.RevisingBy = user;
            member.RevisingSince = now;
            member.RevisingReason = reason.Trim();
        }
        if (rel != null) { rel.RevisedBy = user; rel.RevisedAt = now; rel.RevisedReason = reason.Trim(); }
        ActivityLog.Add(db, "revise", user, file.Repo, $"{user} started a revise of {file.Number}: {reason.Trim()}",
            file.Id, file.Number, file.Path);
        await db.SaveChangesAsync(ct);
        hub.Publish(new PortalEvent("revise", file.Repo, user, file.Path, file.Number, $"{user} is revising {file.Number}",
            new { fileId = file.Id }));
        return file;
    }

    // Called by the pre-receive hook. Messages are shown to the student.
    public async Task<HookCheckResult> HookCheck(string repo, string pusher, IEnumerable<string> pushOptions,
        IEnumerable<string> paths, CancellationToken ct)
    {
        var problems = new List<string>();
        if (!_o.IsWatched(repo)) return new HookCheckResult(true, problems);
        var options = pushOptions.ToArray();
        var versions = options.Where(v => v.StartsWith("pdm-client=", StringComparison.Ordinal)).ToArray();
        // Website check ins are made by the portal, so they are always current.
        var web = versions.Length == 1 && versions[0] == "pdm-client=" + _o.WebClient;
        var maintenance = versions.Length == 0 && (pusher.Equals(_o.ServiceUser, StringComparison.OrdinalIgnoreCase) ||
            (pusher.Equals(_o.AddinMaintenanceUser, StringComparison.OrdinalIgnoreCase) &&
                options.Contains("pdm-maintenance")));
        if (!maintenance && !web && _o.CheckAddinVersion(versions.Length == 1 ? versions[0]["pdm-client=".Length..] : null) is { } update)
            return new HookCheckResult(false, [update]);
        repo = _o.CanonicalRepo(repo);
        var cad = paths.Select(VaultPaths.ToCad).Select(p => p.ToLowerInvariant()).Distinct().ToList();
        if (cad.Count == 0) return new HookCheckResult(true, problems);
        var revise = pushOptions.Where(o => o.StartsWith("pdm-revise=", StringComparison.Ordinal))
            .Select(o => o["pdm-revise=".Length..].Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Released files stay open for work. The release is a tagged snapshot, and the next release replaces it.
        // Only the older revise flow still limits who can check in.
        var files = await db.Files.AsNoTracking()
            .Where(f => f.Repo == repo && !f.Deleted && f.State == FileState.Revising && cad.Contains(f.Path.ToLower()))
            .ToListAsync(ct);
        foreach (var f in files.OrderBy(f => f.Path))
        {
            var name = VaultPaths.FileName(f.Path);
            if (!string.Equals(f.RevisingBy, pusher, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} is being revised by {f.RevisingBy}. Only {f.RevisingBy} can check in changes to it.");
            }
            else if (f.Number == null || !revise.Contains(f.Number))
            {
                problems.Add($"{name} is being revised. Check it in from SOLIDWORKS with the 6147 tab so the revise is sent along.");
            }
        }
        var revising = files.Where(f => f.State == FileState.Revising &&
            string.Equals(f.RevisingBy, pusher, StringComparison.OrdinalIgnoreCase) &&
            f.Number != null && revise.Contains(f.Number)).Select(f => f.Number!).Distinct().ToArray();
        if (revising.Length > 0)
        {
            var releases = await db.Releases.AsNoTracking().Where(r => r.Repo == repo && revising.Contains(r.Number))
                .OrderByDescending(r => r.ReleasedAt).ToListAsync(ct);
            foreach (var release in releases.DistinctBy(r => r.Number).Where(r => r.DrawingPaths.Length > 0))
                if (release.DrawingPaths.Append(release.Path).Any(p => !cad.Contains(p.ToLowerInvariant())))
                    problems.Add($"Check in {release.Number} and its drawing together from the 6147 tab.");
        }
        return new HookCheckResult(problems.Count == 0, problems);
    }
}

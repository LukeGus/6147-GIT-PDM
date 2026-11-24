using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Workflow;

public sealed record HookCheckResult(bool Ok, List<string> Problems);

public sealed class WorkflowService(PortalDb db, GiteaClient gitea, Indexer indexer, EventHub hub, IOptions<PortalOptions> options)
{
    private readonly PortalOptions _o = options.Value;

    public async Task<Release> Release(string user, long fileId, string? commitSha, string? comment, CancellationToken ct, string? expectedRevision = null)
    {
        if (string.IsNullOrWhiteSpace(comment)) throw new PortalProblem(400, "Add a comment that says what this release is for.");
        var file = await db.Files.FindAsync([fileId], ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (file.Deleted) throw new PortalProblem(409, "That file was deleted. Restore it first.");
        if (string.IsNullOrEmpty(file.Number)) throw new PortalProblem(409, "This file has no part number, so it cannot be released.");
        if (file.State == FileState.Released)
            throw new PortalProblem(409, $"{file.Number} is already released at revision {file.Revision}. Revise it first.");
        if (file.State == FileState.Revising)
            throw new PortalProblem(409, $"{file.Number} is being revised by {file.RevisingBy}. Check in the changes first.");

        await indexer.Run(file.Repo, false, ct);
        db.ChangeTracker.Clear();
        file = (await db.Files.FindAsync([fileId], ct))!;

        IndexedCommit? commit;
        if (string.IsNullOrWhiteSpace(commitSha))
        {
            commit = await db.Versions.Where(v => v.FileId == fileId).OrderByDescending(v => v.Seq).Select(v => v.Commit).FirstAsync(ct);
        }
        else
        {
            var sha = commitSha.Trim().ToLowerInvariant();
            commit = await db.Commits.FirstOrDefaultAsync(c => c.Repo == file.Repo && c.Sha == sha, ct)
                ?? throw new PortalProblem(400, "That check-in is not on the server yet. Check in first, then release.");
        }
        var version = await db.Versions.Where(v => v.FileId == fileId && v.Seq <= commit.Seq)
            .OrderByDescending(v => v.Seq).FirstOrDefaultAsync(ct);
        if (version == null || version.Change == "D")
            throw new PortalProblem(400, "The file is not in that check-in.");

        var settings = await NumberService.LatestSettings(db, file.Repo, ct) ?? VaultSettings.Default(0, 0);
        var last = await db.Releases.Where(r => r.Repo == file.Repo && r.Number == file.Number)
            .OrderByDescending(r => r.ReleasedAt).Select(r => r.Revision).FirstOrDefaultAsync(ct);
        var rev = Revisions.Next(last, settings.RevFirst, settings.RevSkip);
        if (expectedRevision != null && rev != expectedRevision)
            throw new PortalProblem(409, $"The next revision is {rev}. Make the shop package again with that revision.");
        var rules = await db.Settings.AsNoTracking().Where(s => s.Repo == file.Repo)
            .OrderByDescending(s => s.Seq).Select(s => s.Json).FirstOrDefaultAsync(ct);
        ReleaseCard.Check(rules, version, file.Kind, rev);
        var tag = $"release/{file.Number}/{rev}";
        if (await gitea.TagExists(file.Repo, tag, ct))
            throw new PortalProblem(409, $"The tag {tag} already exists. Ask an admin to look at it.");
        await gitea.CreateTag(file.Repo, tag, commit.Sha, $"{file.Number} revision {rev} released by {user}.\n\n{comment.Trim()}", ct);

        var release = new Release
        {
            FileId = file.Id, Repo = file.Repo, Number = file.Number!, Revision = rev, Comment = comment.Trim(),
            ReleasedBy = user, ReleasedAt = DateTimeOffset.UtcNow, CommitSha = commit.Sha, Path = version.Path,
            LfsOid = version.LfsOid, MetaBlob = version.MetaBlob, TagName = tag,
        };
        db.Releases.Add(release);
        file.State = FileState.Released;
        file.Revision = rev;
        ActivityLog.Add(db, "release", user, file.Repo, $"{user} released {file.Number} revision {rev}: {comment.Trim()}",
            file.Id, file.Number, version.Path, commit.Sha);
        await db.SaveChangesAsync(ct);
        hub.Publish(new PortalEvent("release", file.Repo, user, version.Path, file.Number, $"{file.Number} rev {rev} released",
            new { fileId = file.Id, revision = rev, releaseId = release.Id }));
        return release;
    }

    public async Task<PdmFile> Revise(string user, long fileId, string? reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new PortalProblem(400, "Say why this part needs a change.");
        var file = await db.Files.FindAsync([fileId], ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (file.State != FileState.Released)
            throw new PortalProblem(409, file.State == FileState.Revising
                ? $"{file.Number} is already being revised by {file.RevisingBy}."
                : $"{file.Number ?? file.Name} is not released, so you can just check it out and change it.");
        file.State = FileState.Revising;
        file.RevisingBy = user;
        file.RevisingSince = DateTimeOffset.UtcNow;
        file.RevisingReason = reason.Trim();
        var rel = await db.Releases.Where(r => r.FileId == fileId).OrderByDescending(r => r.ReleasedAt).FirstOrDefaultAsync(ct);
        if (rel != null) { rel.RevisedBy = user; rel.RevisedAt = file.RevisingSince; rel.RevisedReason = file.RevisingReason; }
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
        var maintenance = versions.Length == 0 && (pusher.Equals(_o.ServiceUser, StringComparison.OrdinalIgnoreCase) ||
            (pusher.Equals(_o.AddinMaintenanceUser, StringComparison.OrdinalIgnoreCase) &&
                options.Contains("pdm-maintenance")));
        if (!maintenance && _o.CheckAddinVersion(versions.Length == 1 ? versions[0]["pdm-client=".Length..] : null) is { } update)
            return new HookCheckResult(false, [update]);
        repo = _o.CanonicalRepo(repo);
        var cad = paths.Select(VaultPaths.ToCad).Select(p => p.ToLowerInvariant()).Distinct().ToList();
        if (cad.Count == 0) return new HookCheckResult(true, problems);
        var revise = pushOptions.Where(o => o.StartsWith("pdm-revise=", StringComparison.Ordinal))
            .Select(o => o["pdm-revise=".Length..].Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var files = await db.Files.AsNoTracking()
            .Where(f => f.Repo == repo && !f.Deleted && f.State != FileState.WorkInProgress && cad.Contains(f.Path.ToLower()))
            .ToListAsync(ct);
        foreach (var f in files.OrderBy(f => f.Path))
        {
            var name = VaultPaths.FileName(f.Path);
            if (f.State == FileState.Released)
            {
                problems.Add($"{name} is released (revision {f.Revision}). Use Revise in SOLIDWORKS before you change it.");
            }
            else if (!string.Equals(f.RevisingBy, pusher, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} is being revised by {f.RevisingBy}. Only {f.RevisingBy} can check in changes to it.");
            }
            else if (f.Number == null || !revise.Contains(f.Number))
            {
                problems.Add($"{name} is being revised. Check it in from SOLIDWORKS with the 6147 tab so the revise is sent along.");
            }
        }
        return new HookCheckResult(problems.Count == 0, problems);
    }
}

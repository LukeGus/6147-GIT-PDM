using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Locks;

// Keeps a copy of Gitea's LFS locks so the portal can show who has what.
public sealed class LockService(PortalDb db, GiteaClient gitea, EventHub hub, IOptions<PortalOptions> options)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<int> RefreshAll(CancellationToken ct)
    {
        var n = 0;
        foreach (var repo in options.Value.Repos)
            if (await gitea.RepoExists(repo, ct)) n += await Refresh(repo, ct);
        return n;
    }

    // Returns how many locks were added or removed.
    public async Task<int> Refresh(string repo, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var live = await gitea.ListLocks(repo, ct);
            var now = DateTimeOffset.UtcNow;
            var known = await db.Locks.Where(l => l.Repo == repo).ToDictionaryAsync(l => l.LockId, ct);
            var events = new List<PortalEvent>();
            foreach (var l in live)
            {
                if (known.Remove(l.Id, out var row)) { row.SeenAt = now; continue; }
                db.Locks.Add(new LockMirror { Repo = repo, LockId = l.Id, Path = l.Path, Owner = l.Owner, LockedAt = l.LockedAt, SeenAt = now });
                events.Add(new PortalEvent("lock", repo, l.Owner, l.Path, null, $"{l.Owner} checked out {l.Path}",
                    new { action = "added", id = l.Id }));
            }
            foreach (var gone in known.Values)
            {
                db.Locks.Remove(gone);
                events.Add(new PortalEvent("lock", repo, gone.Owner, gone.Path, null, $"{gone.Path} is no longer checked out",
                    new { action = "removed", id = gone.LockId }));
            }
            await db.SaveChangesAsync(ct);
            foreach (var e in events) hub.Publish(e);
            return events.Count;
        }
        finally { Gate.Release(); }
    }

    public async Task<LockMirror> Break(string repo, string lockId, string admin, string? reason, CancellationToken ct)
    {
        await Refresh(repo, ct);
        var row = await db.Locks.FirstOrDefaultAsync(l => l.Repo == repo && l.LockId == lockId, ct)
            ?? throw new PortalProblem(404, "That check out is gone already. Refresh the list.");
        await gitea.ForceUnlock(repo, lockId, ct);
        var why = string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason.Trim()}";
        ActivityLog.Add(db, "lock.break", admin, repo,
            $"{admin} broke {row.Owner}'s check out of {row.Path}. Unsaved work by {row.Owner} on it is lost.{why}",
            path: row.Path);
        db.Locks.Remove(row);
        db.Notifications.Add(new Notification
        {
            User = row.Owner, Type = "broken", From = admin, Repo = repo, Path = row.Path, CreatedAt = DateTimeOffset.UtcNow,
            Text = $"{admin} broke your check out of {VaultPaths.FileName(row.Path)}. Save a copy of any changes you still have.{why}",
        });
        await db.CheckoutNotes.Where(n => n.Repo == repo && n.LockId == lockId).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        hub.Publish(new PortalEvent("lock", repo, admin, row.Path, null, $"{admin} broke the check out of {row.Path}",
            new { action = "broken", id = lockId, owner = row.Owner }));
        return row;
    }
}

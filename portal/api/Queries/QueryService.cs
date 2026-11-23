using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Queries;

public sealed record FileSummary(long Id, string Repo, string Path, string Name, string Kind, string? Number, string? Description,
    string State, string? Revision, bool Deleted, DateTimeOffset UpdatedAt);

public sealed record VersionDto(long Id, string Commit, int Seq, string Path, string Change, string? LfsOid, long? LfsSize,
    string Author, string Comment, DateTimeOffset Date, string? MetaError, string? ReleasedRevision);

public sealed record LockDto(string Id, string Repo, string Path, string Owner, DateTimeOffset LockedAt, double AgeHours,
    long? FileId, string? Number, string? Name);

public sealed record ReleaseDto(long Id, string Number, string Revision, string Comment, string ReleasedBy, DateTimeOffset ReleasedAt,
    string Commit, string Path, string? LfsOid, string Tag, string? RevisedBy, DateTimeOffset? RevisedAt, string? RevisedReason,
    List<ShopFileDto> ShopFiles);

public sealed record ShopFileDto(string Name, long Size, string Sha256, string UploadedBy, DateTimeOffset UploadedAt);

public sealed record FileDetail(FileSummary File, JsonElement Properties, JsonElement? Meta, VersionDto? Latest,
    LockDto? Lock, string? RevisingBy, DateTimeOffset? RevisingSince, string? RevisingReason, List<string> Previews,
    List<ReleaseDto> Releases);

public sealed record BomRow(int Level, long? FileId, string Path, string? Number, string? Name, string? Configuration,
    int Quantity, int TotalQuantity, string? Process, string? Vendor, string? Material, string? State, string? Revision, bool Missing);

public sealed record WhereUsedRow(long FileId, string Path, string? Number, string Name, string? Configuration, int? Quantity);

public sealed record DeletedDto(long FileId, string Repo, string Path, string? Number, string DeletedBy, DateTimeOffset DeletedAt,
    string DeletedInCommit, string RestoreFromCommit, string? LastLfsOid, string RestoreCommand);

public sealed record SearchHit(FileSummary File, float Rank);

public sealed class QueryService(PortalDb db, IOptions<PortalOptions> options)
{
    private readonly PortalOptions _o = options.Value;

    public static FileSummary Summary(PdmFile f) =>
        new(f.Id, f.Repo, f.Path, f.Name, f.Kind, f.Number, f.Description, f.State.ToString(), f.Revision, f.Deleted, f.UpdatedAt);

    public async Task<List<SearchHit>> Search(string? repo, string q, int limit, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        limit = Math.Clamp(limit, 1, 100);
        var ts = VaultPaths.TsQuery(q ?? "");
        if (ts == null) return new();
        var raw = q!.Trim().ToLowerInvariant();
        var hits = await db.Files.AsNoTracking()
            .Where(f => f.Repo == repo && !f.Deleted &&
                (f.SearchVector.Matches(EF.Functions.ToTsQuery("simple", ts)) || (f.Number != null && f.Number.ToLower().Contains(raw))))
            .Select(f => new { f, rank = f.SearchVector.Rank(EF.Functions.ToTsQuery("simple", ts)) })
            .OrderByDescending(x => x.rank).ThenBy(x => x.f.Path)
            .Take(limit).ToListAsync(ct);
        return hits.Select(h => new SearchHit(Summary(h.f), h.rank)).ToList();
    }

    public async Task<FileDetail> File(long id, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new PortalProblem(404, "That file was not found.");
        var latest = f.LatestVersionId == null ? null : await Versions(db.Versions.Where(v => v.Id == f.LatestVersionId), f.Id, ct);
        var meta = f.LatestVersionId == null ? null
            : await db.Versions.Where(v => v.Id == f.LatestVersionId).Select(v => v.Meta).FirstOrDefaultAsync(ct);
        var lk = (await Locks(f.Repo, ct)).FirstOrDefault(l => l.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase));
        var previews = new List<string>();
        var oid = latest?.FirstOrDefault()?.LfsOid;
        if (oid != null)
            previews = await db.Blobs.Where(b => b.Oid == oid).Select(b => b.Name).ToListAsync(ct);
        return new FileDetail(Summary(f), f.Properties.RootElement.Clone(), meta?.RootElement.Clone(), latest?.FirstOrDefault(), lk,
            f.RevisingBy, f.RevisingSince, f.RevisingReason, previews, await Releases(f.Id, ct));
    }

    public async Task<List<ReleaseDto>> Releases(long fileId, CancellationToken ct) =>
        (await db.Releases.AsNoTracking().Include(r => r.ShopFiles).Where(r => r.FileId == fileId)
            .OrderByDescending(r => r.ReleasedAt).ToListAsync(ct)).Select(ToDto).ToList();

    public static ReleaseDto ToDto(Release r) => new(r.Id, r.Number, r.Revision, r.Comment, r.ReleasedBy, r.ReleasedAt, r.CommitSha,
        r.Path, r.LfsOid, r.TagName, r.RevisedBy, r.RevisedAt, r.RevisedReason,
        r.ShopFiles.OrderBy(s => s.Name).Select(s => new ShopFileDto(s.Name, s.Size, s.Sha256, s.UploadedBy, s.UploadedAt)).ToList());

    public async Task<List<VersionDto>> History(long id, CancellationToken ct)
    {
        if (!await db.Files.AnyAsync(f => f.Id == id, ct)) throw new PortalProblem(404, "That file was not found.");
        return await Versions(db.Versions.Where(v => v.FileId == id), id, ct);
    }

    private async Task<List<VersionDto>> Versions(IQueryable<FileVersion> q, long fileId, CancellationToken ct)
    {
        var rels = await db.Releases.Where(r => r.FileId == fileId).Select(r => new { r.CommitSha, r.Revision }).ToListAsync(ct);
        var rows = await q.AsNoTracking().OrderByDescending(v => v.Seq)
            .Select(v => new { v, v.Commit.Sha, v.Commit.Author, v.Commit.Message, v.Commit.Date }).ToListAsync(ct);
        return rows.Select(r => new VersionDto(r.v.Id, r.Sha, r.v.Seq, r.v.Path, r.v.Change, r.v.LfsOid, r.v.LfsSize, r.Author,
            r.Message, r.Date, r.v.MetaError, rels.FirstOrDefault(x => x.CommitSha == r.Sha)?.Revision)).ToList();
    }

    public async Task<List<LockDto>> Locks(string? repo, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var locks = await db.Locks.AsNoTracking().Where(l => l.Repo == repo).OrderBy(l => l.LockedAt).ToListAsync(ct);
        var paths = locks.Select(l => l.Path.ToLower()).ToList();
        var files = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && paths.Contains(f.Path.ToLower()))
            .ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        return locks.Select(l =>
        {
            var f = files.FirstOrDefault(x => x.Path.Equals(l.Path, StringComparison.OrdinalIgnoreCase));
            return new LockDto(l.LockId, l.Repo, l.Path, l.Owner, l.LockedAt, Math.Round((now - l.LockedAt).TotalHours, 1),
                f?.Id, f?.Number, f?.Name ?? VaultPaths.FileName(l.Path));
        }).ToList();
    }

    // The newest version of every file at or before seq, keyed by lower case path. Deleted files are left out.
    private async Task<Dictionary<string, FileVersion>> Snapshot(string repo, int seq, CancellationToken ct)
    {
        var versions = await db.Versions.FromSqlInterpolated(
                $"SELECT DISTINCT ON (file_id) * FROM file_versions WHERE repo = {repo} AND seq <= {seq} ORDER BY file_id, seq DESC")
            .AsNoTracking().Include(v => v.References).Include(v => v.File).ToListAsync(ct);
        var map = new Dictionary<string, FileVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in versions.Where(v => v.Change != "D")) map[v.Path] = v;
        return map;
    }

    private async Task<(string Repo, int Seq)> ResolveSeq(PdmFile f, string? commit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(commit))
        {
            var max = await db.Commits.Where(c => c.Repo == f.Repo).MaxAsync(c => (int?)c.Seq, ct) ?? 0;
            return (f.Repo, max);
        }
        var sha = commit.Trim().ToLowerInvariant();
        var c = await db.Commits.Where(x => x.Repo == f.Repo && (x.Sha == sha || (sha.Length >= 7 && x.Sha.StartsWith(sha))))
            .OrderByDescending(x => x.Seq).FirstOrDefaultAsync(ct)
            ?? throw new PortalProblem(404, "That check-in was not found.");
        return (f.Repo, c.Seq);
    }

    private static string? Prop(FileVersion v, string name, string? configuration)
    {
        if (v.Meta == null) return null;
        var root = v.Meta.RootElement;
        if (root.TryGetProperty("configurations", out var cfgs) && cfgs.ValueKind == JsonValueKind.Array)
        {
            JsonElement? pick = null;
            foreach (var c in cfgs.EnumerateArray())
            {
                if (pick == null) pick = c;
                if (configuration != null && c.TryGetProperty("name", out var n) && n.GetString() == configuration) { pick = c; break; }
            }
            if (pick is { } p && p.TryGetProperty("properties", out var pp) && pp.TryGetProperty(name, out var val)) return val.GetString();
        }
        return root.TryGetProperty("properties", out var fp) && fp.TryGetProperty(name, out var fv) ? fv.GetString() : null;
    }

    public async Task<List<BomRow>> Bom(long id, string? commit, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new PortalProblem(404, "That file was not found.");
        var (repo, seq) = await ResolveSeq(f, commit, ct);
        var snap = await Snapshot(repo, seq, ct);
        var top = snap.Values.FirstOrDefault(v => v.FileId == id)
            ?? throw new PortalProblem(404, "The file did not exist in that check-in.");
        var rows = new List<BomRow>();

        void Walk(FileVersion parent, int level, int multiplier, HashSet<long> path)
        {
            if (level > 30) return;
            foreach (var r in parent.References.OrderBy(r => r.ChildPath))
            {
                var qty = r.Quantity ?? 1;
                if (!snap.TryGetValue(r.ChildPath, out var child))
                {
                    rows.Add(new BomRow(level, null, r.ChildPath, null, VaultPaths.FileName(r.ChildPath), r.Configuration, qty,
                        qty * multiplier, null, null, null, null, null, true));
                    continue;
                }
                rows.Add(new BomRow(level, child.FileId, child.Path, child.Number, child.File.Name, r.Configuration, qty, qty * multiplier,
                    Prop(child, "Process", r.Configuration), Prop(child, "Vendor", r.Configuration),
                    Prop(child, "Material", r.Configuration), child.File.State.ToString(), child.File.Revision, false));
                if (child.References.Count > 0 && path.Add(child.FileId))
                {
                    Walk(child, level + 1, qty * multiplier, path);
                    path.Remove(child.FileId);
                }
            }
        }

        if (top.File.Kind != "drawing") Walk(top, 1, 1, new HashSet<long> { top.FileId });
        return rows;
    }

    public async Task<List<WhereUsedRow>> WhereUsed(long id, string? commit, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new PortalProblem(404, "That file was not found.");
        var (repo, seq) = await ResolveSeq(f, commit, ct);
        var snap = await Snapshot(repo, seq, ct);
        var me = snap.Values.FirstOrDefault(v => v.FileId == id);
        if (me == null) return new();
        return snap.Values
            .SelectMany(v => v.References.Where(r => r.ChildPath.Equals(me.Path, StringComparison.OrdinalIgnoreCase)).Select(r => (v, r)))
            .OrderBy(x => x.v.Path)
            .Select(x => new WhereUsedRow(x.v.FileId, x.v.Path, x.v.Number, x.v.File.Name, x.r.Configuration, x.r.Quantity))
            .ToList();
    }

    public async Task<List<DeletedDto>> Deleted(string? repo, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var rows = await db.Files.AsNoTracking().Where(f => f.Repo == repo && f.Deleted && f.DeletedCommit != null)
            .Select(f => new { f, c = f.DeletedCommit! })
            .OrderByDescending(x => x.c.Seq).Take(500).ToListAsync(ct);
        var ids = rows.Select(r => r.f.Id).ToList();
        var lastOids = await db.Versions.Where(v => ids.Contains(v.FileId) && v.LfsOid != null)
            .GroupBy(v => v.FileId).Select(g => new { g.Key, Oid = g.OrderByDescending(v => v.Seq).First().LfsOid }).ToListAsync(ct);
        return rows.Select(r => new DeletedDto(r.f.Id, r.f.Repo, r.f.Path, r.f.Number, r.c.Author, r.c.Date, r.c.Sha, r.c.ParentSha,
            lastOids.FirstOrDefault(o => o.Key == r.f.Id)?.Oid,
            $"git restore --source={r.c.ParentSha} -- \"{r.f.Path}\" \"{VaultPaths.CadToMeta(r.f.Path)}\"")).ToList();
    }

    public async Task<List<Activity>> Activity(string? repo, long? before, int limit, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        limit = Math.Clamp(limit, 1, 200);
        var q = db.Activities.AsNoTracking().Where(a => a.Repo == repo);
        if (before != null) q = q.Where(a => a.Id < before);
        return await q.OrderByDescending(a => a.Id).Take(limit).ToListAsync(ct);
    }
}

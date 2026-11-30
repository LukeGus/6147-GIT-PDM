using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Auth;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Queries;

public sealed record FileSummary(long Id, string Repo, string Path, string Name, string Kind, string? Number, string? Description,
    string State, string? Revision, bool Deleted, DateTimeOffset UpdatedAt);

public sealed record VersionDto(long Id, string Commit, int Seq, string Path, string Change, string? LfsOid, long? LfsSize,
    string Author, string Comment, DateTimeOffset Date, string? MetaError, string? ReleasedRevision);

public sealed record LockDto(string Id, string Repo, string Path, string Owner, DateTimeOffset LockedAt, double AgeHours,
    long? FileId, string? Number, string? Name, string? OwnerName = null, string? Note = null, string? Source = null, string? Kind = null);

public sealed record ReleaseDto(long Id, string Number, string Revision, string Comment, string ReleasedBy, DateTimeOffset ReleasedAt,
    string Commit, string Path, string? LfsOid, string Tag, string? RevisedBy, DateTimeOffset? RevisedAt, string? RevisedReason,
    List<ShopFileDto> ShopFiles, string[] DrawingPaths, string? PackageStatus);

public sealed record ShopFileDto(string Name, long Size, string Sha256, string UploadedBy, DateTimeOffset UploadedAt);

public sealed record FileDetail(FileSummary File, JsonElement Properties, JsonElement? Meta, VersionDto? Latest,
    LockDto? Lock, string? RevisingBy, DateTimeOffset? RevisingSince, string? RevisingReason, List<string> Previews,
    List<ReleaseDto> Releases);

public sealed record BomRow(int Level, long? FileId, string Path, string? Number, string? Name, string? Configuration,
    int Quantity, int TotalQuantity, string? Process, string? Material, string? State, string? Revision, bool Missing);

public sealed record WhereUsedRow(long FileId, string Path, string? Number, string Name, string? Configuration, int? Quantity);

public sealed record DeletedDto(long FileId, string Repo, string Path, string? Number, string DeletedBy, DateTimeOffset DeletedAt,
    string DeletedInCommit, string RestoreFromCommit, string? LastLfsOid, string RestoreCommand);

public sealed record SearchHit(FileSummary File, float Rank);

public sealed record TreeFolder(string Name, string Path, int Files);
public sealed record TreeFile(FileSummary File, string? CheckedOutBy, DateTimeOffset? CheckedOutAt, string? PreviewOid, string? CheckedOutByName = null);
public sealed record TreeDto(string Path, List<TreeFolder> Folders, List<TreeFile> Files);
public sealed record OverviewFolder(string Path, int Files, int CheckedOut, DateTimeOffset? LastAt, string? LastBy);
public sealed record OverviewSubsystem(string Code, string Name, string Path);
public sealed record TreeOverview(int? Season, List<OverviewSubsystem> Subsystems, List<OverviewFolder> Folders);

public sealed record RecentRelease(ReleaseDto Release, long? FileId, string Name, string? Description, string Kind, bool Current);

public sealed record ShopItem(long ReleaseId, long? FileId, string Number, string Name, string? Description, string Revision,
    string? Material, string ReleasedBy, DateTimeOffset ReleasedAt, string Comment, List<ShopFileDto> Files,
    bool Made, string? MadeBy, DateTimeOffset? MadeAt, DateTimeOffset? ArchivedAt,
    bool CanReopen, string Commit, string Path, IReadOnlyList<string> DrawingPaths, string? PackageStatus);
public sealed record ShopGroup(string Process, List<ShopItem> Items);

public sealed class QueryService(PortalDb db, IOptions<PortalOptions> options, Membership membership)
{
    private readonly PortalOptions _o = options.Value;

    private static string Display(IReadOnlyDictionary<string, string> names, string login) => names.GetValueOrDefault(login) ?? login;
    private static string? DisplayOptional(IReadOnlyDictionary<string, string> names, string? login) => login == null ? null : Display(names, login);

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
            DisplayOptional(await membership.DisplayNames(ct), f.RevisingBy), f.RevisingSince, f.RevisingReason, previews, await Releases(f.Id, ct));
    }

    // A restored model is a new file row, so its earlier releases are found by number too.
    private IQueryable<Release> ReleasesFor(long fileId) => db.Releases.Where(r => r.FileId == fileId ||
        db.Files.Any(f => f.Id == fileId && f.Repo == r.Repo && f.Kind != "drawing" && f.Number != null && f.Number == r.Number) ||
        db.Files.Any(f => f.Id == fileId && f.Repo == r.Repo && f.Kind == "drawing" &&
            (r.DrawingPaths.Contains(f.Path) || db.Versions.Any(v => v.FileId == f.Id && r.DrawingPaths.Contains(v.Path)))));

    public async Task<List<ReleaseDto>> Releases(long fileId, CancellationToken ct)
    {
        var rows = await ReleasesFor(fileId).AsNoTracking().Include(r => r.ShopFiles)
            .OrderByDescending(r => r.ReleasedAt).ToListAsync(ct);
        if (rows.Count == 0) return new();
        var names = await membership.DisplayNames(ct);
        return rows.Select(r => ToDto(r, names)).ToList();
    }

    public static ReleaseDto ToDto(Release r, IReadOnlyDictionary<string, string>? names = null) =>
        new(r.Id, r.Number, r.Revision, r.Comment, names == null ? r.ReleasedBy : Display(names, r.ReleasedBy), r.ReleasedAt, r.CommitSha,
            r.Path, r.LfsOid, r.TagName, names == null ? r.RevisedBy : DisplayOptional(names, r.RevisedBy), r.RevisedAt, r.RevisedReason,
            r.ShopFiles.OrderBy(s => s.Name).Select(s => new ShopFileDto(s.Name, s.Size, s.Sha256,
                names == null ? s.UploadedBy : Display(names, s.UploadedBy), s.UploadedAt)).ToList(), r.DrawingPaths, r.PackageStatus);

    public async Task<List<VersionDto>> History(long id, CancellationToken ct)
    {
        if (!await db.Files.AnyAsync(f => f.Id == id, ct)) throw new PortalProblem(404, "That file was not found.");
        return await Versions(db.Versions.Where(v => v.FileId == id), id, ct);
    }

    private async Task<List<VersionDto>> Versions(IQueryable<FileVersion> q, long fileId, CancellationToken ct)
    {
        var rels = await ReleasesFor(fileId).Select(r => new { r.CommitSha, r.Revision }).ToListAsync(ct);
        var rows = await q.AsNoTracking().OrderByDescending(v => v.Seq)
            .Select(v => new { v, v.Commit.Sha, v.Commit.Author, v.Commit.Message, v.Commit.Date }).ToListAsync(ct);
        return rows.Select(r => new VersionDto(r.v.Id, r.Sha, r.v.Seq, r.v.Path, r.v.Change, r.v.LfsOid, r.v.LfsSize, r.Author,
            r.Message, r.Date, r.v.MetaError, rels.FirstOrDefault(x => x.CommitSha == r.Sha)?.Revision)).ToList();
    }

    public async Task<List<LockDto>> Locks(string? repo, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var locks = await db.Locks.AsNoTracking().Where(l => l.Repo == repo).OrderBy(l => l.LockedAt).ToListAsync(ct);
        if (locks.Count == 0) return new();
        var names = await membership.DisplayNames(ct);
        var paths = locks.Select(l => l.Path.ToLower()).ToList();
        var files = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && paths.Contains(f.Path.ToLower()))
            .ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var ids = locks.Select(l => l.LockId).ToList();
        var notes = await db.CheckoutNotes.AsNoTracking().Where(n => n.Repo == repo && ids.Contains(n.LockId)).ToDictionaryAsync(n => n.LockId, ct);
        return locks.Select(l =>
        {
            var f = files.FirstOrDefault(x => x.Path.Equals(l.Path, StringComparison.OrdinalIgnoreCase));
            var n = notes.GetValueOrDefault(l.LockId);
            return new LockDto(l.LockId, l.Repo, l.Path, l.Owner, l.LockedAt, Math.Round((now - l.LockedAt).TotalHours, 1),
                f?.Id, f?.Number, f?.Name ?? VaultPaths.FileName(l.Path), names.GetValueOrDefault(l.Owner), n?.Note, n?.Source, f?.Kind);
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

    public static string? Prop(FileVersion v, string name, string? configuration)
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
                        qty * multiplier, null, null, null, null, true));
                    continue;
                }
                rows.Add(new BomRow(level, child.FileId, child.Path, child.Number, child.File.Name, r.Configuration, qty, qty * multiplier,
                    Prop(child, "Process", r.Configuration),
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

    public async Task<List<Activity>> Activity(string? repo, long? before, int limit, CancellationToken ct, string? user = null, string? type = null)
    {
        repo = _o.CanonicalRepo(repo);
        limit = Math.Clamp(limit, 1, 200);
        var q = db.Activities.AsNoTracking().Where(a => a.Repo == repo);
        if (before != null) q = q.Where(a => a.Id < before);
        if (!string.IsNullOrWhiteSpace(user)) q = q.Where(a => a.User == user);
        if (!string.IsNullOrWhiteSpace(type)) q = q.Where(a => a.Type == type || a.Type.StartsWith(type + "."));
        var rows = await q.OrderByDescending(a => a.Id).Take(limit).ToListAsync(ct);
        if (rows.Count == 0) return rows;
        var names = await membership.DisplayNames(ct);
        foreach (var row in rows)
        {
            if (row.Text.StartsWith(row.User + " ", StringComparison.OrdinalIgnoreCase))
                row.Text = Display(names, row.User) + row.Text[row.User.Length..];
        }
        return rows;
    }

    // One folder level. Folders come from Git (so empty vault folders show) and from indexed files.
    public async Task<TreeDto> Tree(string? repo, string? path, Indexer indexer, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var dir = (path ?? "").Replace('\\', '/').Trim('/');
        var prefix = dir.Length == 0 ? "" : dir + "/";
        var files = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted).ToListAsync(ct);
        var folders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in await indexer.Folders(repo, ct))
            if (f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && f.Length > prefix.Length && !f[prefix.Length..].Contains('/'))
                folders[f] = 0;
        foreach (var f in files)
        {
            if (!f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = f.Path[prefix.Length..];
            var slash = rest.IndexOf('/');
            if (slash < 0) continue;
            var sub = prefix + rest[..slash];
            folders[sub] = folders.GetValueOrDefault(sub) + 1;
        }
        var locks = await Locks(repo, ct);
        var direct = files.Where(f => f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !f.Path[prefix.Length..].Contains('/'))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var ids = direct.Select(f => f.LatestVersionId).ToList();
        var previewOids = await db.Versions.AsNoTracking().Where(v => ids.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.LfsOid, ct);
        var here = direct.Select(f =>
            {
                var l = locks.FirstOrDefault(x => x.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase));
                return new TreeFile(Summary(f), l?.Owner, l?.LockedAt,
                    f.LatestVersionId is long id ? previewOids.GetValueOrDefault(id) : null, l?.OwnerName);
            }).ToList();
        if (dir.Length > 0 && folders.Count == 0 && here.Count == 0 && !(await indexer.Folders(repo, ct)).Contains(dir, StringComparer.OrdinalIgnoreCase))
            throw new PortalProblem(404, "That folder is not in the vault.");
        return new TreeDto(dir,
            folders.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Select(k => new TreeFolder(VaultPaths.FileName(k.Key), k.Key, k.Value)).ToList(),
            here);
    }

    // Every folder with totals for everything under it, plus the season's subsystems. Feeds the Browse home and folder tree.
    public async Task<TreeOverview> Overview(string? repo, Indexer indexer, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var files = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted).ToListAsync(ct);
        var locks = await db.Locks.AsNoTracking().Where(l => l.Repo == repo).Select(l => l.Path).ToListAsync(ct);
        var stats = new Dictionary<string, (int Files, int Locks, PdmFile? Last)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in await indexer.Folders(repo, ct)) stats[f] = (0, 0, null);
        static IEnumerable<string> Parents(string path)
        {
            for (var i = path.LastIndexOf('/'); i > 0; i = path.LastIndexOf('/', i - 1)) yield return path[..i];
        }
        foreach (var f in files)
            foreach (var dir in Parents(f.Path))
            {
                var s = stats.GetValueOrDefault(dir);
                stats[dir] = (s.Files + 1, s.Locks, s.Last == null || f.UpdatedAt > s.Last.UpdatedAt ? f : s.Last);
            }
        foreach (var l in locks)
            foreach (var dir in Parents(l))
                if (stats.TryGetValue(dir, out var s)) stats[dir] = (s.Files, s.Locks + 1, s.Last);
        var ids = stats.Values.Where(s => s.Last?.LatestVersionId != null).Select(s => s.Last!.LatestVersionId!.Value).Distinct().ToList();
        var authors = await db.Versions.AsNoTracking().Where(v => ids.Contains(v.Id))
            .Select(v => new { v.Id, v.Commit.Author }).ToDictionaryAsync(v => v.Id, v => v.Author, ct);
        var names = await membership.DisplayNames(ct);

        var json = await db.Settings.AsNoTracking().Where(s => s.Repo == repo).OrderByDescending(s => s.Seq)
            .Select(s => s.Json).FirstOrDefaultAsync(ct);
        int? season = null;
        var subs = new List<OverviewSubsystem>();
        if (json?.RootElement is { ValueKind: JsonValueKind.Object } root)
        {
            if (root.TryGetProperty("season", out var y) && y.TryGetInt32(out var year)) season = year;
            if (season != null && root.TryGetProperty("subsystems", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var s in list.EnumerateArray())
                {
                    var folder = s.TryGetProperty("folder", out var fo) ? fo.GetString()?.Trim('/') : null;
                    if (folder == null || !folder.StartsWith($"{season}/Robot/", StringComparison.OrdinalIgnoreCase)) continue;
                    subs.Add(new(s.GetProperty("code").GetString() ?? "", s.GetProperty("name").GetString() ?? "", folder));
                }
        }
        return new TreeOverview(season, subs, stats.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).Select(k =>
        {
            var by = k.Value.Last?.LatestVersionId is long id && authors.TryGetValue(id, out var a) ? Display(names, a) : null;
            return new OverviewFolder(k.Key, k.Value.Files, k.Value.Locks, k.Value.Last?.UpdatedAt, by);
        }).ToList());
    }

    public async Task<List<LibraryItem>> Library(string? repo, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var settings = await db.Settings.AsNoTracking().Where(s => s.Repo == repo).OrderByDescending(s => s.Seq)
            .Select(s => s.Json).FirstOrDefaultAsync(ct);
        var root = LibraryIndex.LibraryRoot(settings?.RootElement);
        var prefix = root + "/";
        var files = await db.Files.AsNoTracking()
            .Where(f => f.Repo == repo && !f.Deleted && (f.Kind == "part" || f.Kind == "assembly") &&
                (f.Path.StartsWith(prefix) || f.Path.Contains("/Field/") || f.Path.Contains("/KoP/")))
            .ToListAsync(ct);
        var ids = files.Select(f => f.LatestVersionId).ToList();
        var previews = await db.Versions.AsNoTracking().Where(v => ids.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.LfsOid, ct);
        return LibraryIndex.Build(files, root, previews);
    }

    public async Task<List<RecentRelease>> RecentReleases(string? repo, int limit, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        limit = Math.Clamp(limit, 1, 100);
        var rows = await db.Releases.AsNoTracking().Include(r => r.ShopFiles).Include(r => r.File)
            .Where(r => r.Repo == repo).OrderByDescending(r => r.ReleasedAt).Take(limit).ToListAsync(ct);
        if (rows.Count == 0) return new();
        var names = await membership.DisplayNames(ct);
        return rows.Select(r => new RecentRelease(ToDto(r, names), r.FileId, r.File?.Name ?? VaultPaths.FileName(r.Path), r.File?.Description,
            r.File?.Kind ?? VaultPaths.KindFromPath(r.Path), r.RevisedAt == null && r.File?.State == FileState.Released)).ToList();
    }

    public async Task<List<ShopGroup>> Shop(string? repo, CancellationToken ct, bool archived = false)
    {
        repo = _o.CanonicalRepo(repo);
        var rels = await db.Releases.AsNoTracking().Include(r => r.ShopFiles).Include(r => r.File)
            .Where(r => r.Repo == repo && (archived || (r.RevisedAt == null && r.File != null &&
                !r.File.Deleted && r.File.State == FileState.Released)) &&
                (r.File == null || r.File.Kind == "part"))
            .ToListAsync(ct);
        var versionIds = rels.Select(r => r.File?.LatestVersionId).Where(x => x != null).ToList();
        var versions = await db.Versions.AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var releaseOids = rels.Where(r => r.LfsOid != null).Select(r => r.LfsOid).Distinct().ToList();
        var releasedVersions = (await db.Versions.AsNoTracking()
            .Where(v => v.Repo == repo && v.LfsOid != null && releaseOids.Contains(v.LfsOid))
            .OrderByDescending(v => v.Seq).ToListAsync(ct)).ToLookup(v => (v.FileId, v.LfsOid));
        var ids = rels.Select(r => r.Id).ToList();
        var marks = await db.ShopMarks.AsNoTracking().Where(m => ids.Contains(m.ReleaseId)).ToDictionaryAsync(m => m.ReleaseId, ct);
        var names = await membership.DisplayNames(ct);
        var order = await ProcessOrder(repo, ct);

        var items = rels.Where(r => (marks.GetValueOrDefault(r.Id)?.ArchivedAt != null) == archived)
            .Select(r =>
            {
                var v = r.FileId is long fileId ? releasedVersions[(fileId, r.LfsOid)]
                    .FirstOrDefault(version => version.Path == r.Path) : null;
                v ??= !archived && r.File?.LatestVersionId is long vid ? versions.GetValueOrDefault(vid) : null;
                var process = v == null ? null : Prop(v, "Process", null);
                var material = v == null ? null : Prop(v, "Material", null);
                var m = marks.GetValueOrDefault(r.Id);
                var name = r.File?.Name ?? VaultPaths.FileName(r.Path);
                var current = r.RevisedAt == null && r.File is { Deleted: false, State: FileState.Released };
                var item = new ShopItem(r.Id, r.FileId, r.Number, name, r.File?.Description, r.Revision, material, Display(names, r.ReleasedBy),
                    r.ReleasedAt, r.Comment, r.ShopFiles.OrderBy(s => s.Name)
                        .Select(s => new ShopFileDto(s.Name, s.Size, s.Sha256, Display(names, s.UploadedBy), s.UploadedAt)).ToList(),
                    m?.Made ?? false, DisplayOptional(names, m?.By), m?.At, m?.ArchivedAt, current, r.CommitSha, r.Path, r.DrawingPaths, r.PackageStatus);
                return (Process: string.IsNullOrWhiteSpace(process) ? NoProcess : process.Trim(), item);
            }).Where(row => archived || (IsManufactured(row.item.Path, row.Process) && row.item.CanReopen)).ToList();

        return items.GroupBy(x => x.Process, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key == NoProcess ? int.MaxValue : order.IndexOf(g.Key) is var i and >= 0 ? i : order.Count)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ShopGroup(g.Key, g.Select(x => x.item).OrderBy(x => x.Made).ThenBy(x => x.Number).ToList()))
            .ToList();
    }

    internal static bool IsManufactured(string path, string process)
    {
        var root = path.Split('/')[0];
        return !root.Equals("Library", StringComparison.OrdinalIgnoreCase) &&
            !root.Equals("01 Library", StringComparison.OrdinalIgnoreCase) &&
            !root.Equals("02 Field and KoP", StringComparison.OrdinalIgnoreCase) &&
            !System.Text.RegularExpressions.Regex.IsMatch(path, @"^\d{4}/(Field|KoP)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
            !process.Equals("COTS", StringComparison.OrdinalIgnoreCase) &&
            !process.Equals("Purchased", StringComparison.OrdinalIgnoreCase);
    }

    public const string NoProcess = "No process set";

    private async Task<List<string>> ProcessOrder(string repo, CancellationToken ct)
    {
        var row = await db.Settings.AsNoTracking().Where(s => s.Repo == repo).OrderByDescending(s => s.Seq).FirstOrDefaultAsync(ct);
        if (row == null) return new();
        var root = row.Json.RootElement;
        if (root.TryGetProperty("lists", out var lists) && lists.TryGetProperty("Process", out var p) && p.ValueKind == JsonValueKind.Array)
            return p.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
        return new();
    }
}

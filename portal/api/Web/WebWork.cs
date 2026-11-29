using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Auth;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Locks;
using Pdm.Portal.Numbers;
using Pdm.Portal.Queries;
using Pdm.Portal.Workflow;
using Frc6147.Pdm.Core.Vault;

namespace Pdm.Portal.Web;

public sealed record CheckOutRequest(string? Note);
public sealed record CheckOutResult(string LockId, string Path, long FileId);
public sealed record CardDto(Dictionary<string, string> Properties, List<CardConfig> Configurations, List<MetaRef> References);
public sealed record StagedItemDto(string Name, long Size, string Sha256, string? FromZip, string Role, long? FileId, string? Path,
    string Kind, string? Number, string? Folder, List<CheckLine> Checks, CardDto? Card);
public sealed record MineDto(long FileId, string Path, string Name, string Kind, string? Number, bool Uploaded, CardDto Card);
public sealed record InspectResult(string UploadId, List<StagedItemDto> Files, List<MineDto> CheckedOut);
// A new file without a part number gets one from Subsystem, and is saved as "<number> <NewName>".
public sealed record CheckInItem(string? Name, long? FileId, string? Folder, CardEdit? Card, string? Subsystem = null, string? NewName = null);
public sealed record CardRequest(CardEdit Card);
public sealed record NewFileRequest(string Kind, string Subsystem, string Name);
public sealed record NewFileResult(string Number, string FileName, string Folder, string Download);
public sealed record CheckInRequest(string? UploadId, List<CheckInItem> Items, string Comment, bool KeepCheckedOut);
public sealed record CheckedInFile(long? FileId, string Path, string? LfsOid);
public sealed record CheckInResult(string Commit, List<CheckedInFile> Files);
public sealed record RollbackRequest(long VersionId, string? Comment, bool KeepCheckedOut);
public sealed record RestoreRequest(string? Comment);
public sealed record CopyRequest(string Description);
public sealed record MoveRequest(string Folder, string? Description);
public sealed record AskRequest(string? Message);
public sealed record ReleaseExport(string Name, string Kind, string Member, string? Configuration, string How);
public sealed record ReleasePlan(string Revision, List<string> Members, List<string> Problems, List<ReleaseExport> Exports);
public sealed record WebReleaseRequest(string Comment);
public sealed record WebReleaseResult(ReleaseDto Release, List<ReleaseExport> Exports);
public sealed record NotificationDto(long Id, string Type, string From, string? FromName, long? FileId, string? Path, string Text,
    DateTimeOffset CreatedAt, bool Read);

// Everything a student can do from the website without the add-in. Changes are made as the student
// (their own Gitea token), so the server hook and Who has what treat them like the add-in.
public sealed class WebWork(PortalDb db, GiteaClient gitea, UserGitea users, WebCommitter committer, LockService locks, Indexer indexer,
    NumberService numbers, Staging staging, EventHub hub, WorkflowService workflow, QueryService queries,
    MetaValidator validator, Membership membership, IOptions<PortalOptions> options, ILogger<WebWork> log)
{
    private readonly PortalOptions _o = options.Value;

    private async Task<CardRules> Rules(string repo, CancellationToken ct)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Repo == repo).OrderByDescending(s => s.Seq)
            .Select(s => s.Json).FirstOrDefaultAsync(ct)
            ?? throw new PortalProblem(503, "The portal has not read the vault settings yet. Try again in a minute.");
        return CardRules.Parse(json.RootElement);
    }

    private async Task<List<MaterialProfile>> Materials(string repo, CancellationToken ct)
    {
        var text = await committer.ReadText(repo, MaterialCatalog.VaultPath, ct);
        return text == null ? [] : MaterialCatalog.Parse(text);
    }

    // Only a material picked now has to be on the team list. Older ones stay until someone changes them.
    private static IEnumerable<string> MaterialProblems(string path, JsonObject meta, List<MaterialProfile> materials, JsonObject? previous)
    {
        if (materials.Count == 0 || VaultPaths.KindFromPath(path) != "part") yield break;
        var before = previous == null ? [] : WebCard.Values(previous).Configs;
        foreach (var (name, props) in WebCard.Values(meta).Configs)
            if (props.TryGetValue("Material", out var m) && !string.IsNullOrWhiteSpace(m) && materials.All(x => x.Name != m) &&
                !before.Any(c => c.Key == name && c.Value.TryGetValue("Material", out var old) && old == m))
                yield return $"{VaultPaths.FileName(path)}: pick a material from the team list" + (name.Length > 0 ? $" for {name}." : ".");
    }

    // Numbers given out for a check in that did not go through are used again by the same person.
    private async Task<string> NumberFor(string login, string sub, string kind, string name, CancellationToken ct)
    {
        var again = await db.Reservations.AsNoTracking().Where(r => r.ReservedBy == login && r.Subsystem == sub && r.Kind == kind &&
            r.Description == name && r.UsedAt == null && r.ReleasedAt == null).OrderByDescending(r => r.ReservedAt).Select(r => r.Number).FirstOrDefaultAsync(ct);
        return again ?? (await numbers.Reserve(login, sub, kind, name, ct)).Number;
    }

    private async Task<PdmFile> LiveFile(long id, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (f.Deleted) throw new PortalProblem(409, "That file was deleted. Restore it first.");
        return f;
    }

    private async Task<FileVersion> Latest(PdmFile f, CancellationToken ct) =>
        await db.Versions.AsNoTracking().Include(v => v.Commit).FirstOrDefaultAsync(v => v.Id == f.LatestVersionId, ct)
        ?? throw new PortalProblem(409, "That file has no checked in version yet.");

    private async Task<List<LockMirror>> Fresh(string repo, CancellationToken ct)
    {
        await locks.Refresh(repo, ct);
        return await db.Locks.AsNoTracking().Where(l => l.Repo == repo).ToListAsync(ct);
    }

    private static LockMirror? LockOn(List<LockMirror> all, string path) =>
        all.FirstOrDefault(l => l.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private async Task<string> Name(string login, CancellationToken ct) =>
        (await membership.DisplayNames(ct)).GetValueOrDefault(login) ?? login;

    public static byte[] Pointer(string oid, long size) =>
        Encoding.ASCII.GetBytes($"version https://git-lfs.github.com/spec/v1\noid sha256:{oid}\nsize {size}\n");

    private static JsonObject? MetaOf(FileVersion v) =>
        v.Meta == null ? null : JsonNode.Parse(v.Meta.RootElement.GetRawText()) as JsonObject;

    private async Task<string?> SchemaProblem(string repo, JsonObject meta, string path, CancellationToken ct)
    {
        var text = await committer.ReadText(repo, VaultPaths.MetaSchemaPath, ct);
        Json.Schema.JsonSchema? schema = null;
        if (text != null)
        {
            var key = "web:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            schema = validator.Schema(key, Encoding.UTF8.GetBytes(text));
        }
        using var doc = JsonDocument.Parse(meta.ToJsonString());
        var problem = MetaValidator.Check(schema, doc.RootElement, path);
        return problem == null ? null : $"{VaultPaths.FileName(path)}: the data card {problem}.";
    }

    // Check out

    public async Task<CheckOutResult> CheckOut(ClaimsPrincipal user, long fileId, string? note, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        if (f.Kind == "other") throw new PortalProblem(409, "Only parts, assemblies and drawings are checked out.");
        if (f.State == FileState.Revising && !Same(f.RevisingBy ?? "", user.User()))
            throw new PortalProblem(409, $"{f.Name} is being revised by {await Name(f.RevisingBy!, ct)}.");
        var who = await users.Get(user, ct);
        var l = await gitea.LockAs(who.Token, who.Login, f.Repo, f.Path, ct);
        var row = await db.CheckoutNotes.FindAsync([f.Repo, l.Id], ct);
        if (row == null) db.CheckoutNotes.Add(row = new CheckoutNote { Repo = f.Repo, LockId = l.Id, CreatedAt = DateTimeOffset.UtcNow });
        row.Path = f.Path;
        row.Owner = who.Login;
        row.Source = "web";
        row.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)];
        ActivityLog.Add(db, "checkout", who.Login, f.Repo, $"{who.Login} checked out {f.Name} on the website" +
            (row.Note == null ? "" : $": {row.Note}"), f.Id, f.Number, f.Path);
        await db.SaveChangesAsync(ct);
        await locks.Refresh(f.Repo, ct);
        return new CheckOutResult(l.Id, f.Path, f.Id);
    }

    public async Task UndoCheckOut(ClaimsPrincipal user, long fileId, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fileId, ct) ?? throw new PortalProblem(404, "That file was not found.");
        var who = await users.Get(user, ct);
        var l = LockOn(await Fresh(f.Repo, ct), f.Path);
        if (l == null) return;
        if (!Same(l.Owner, who.Login)) throw new PortalProblem(403, $"{await Name(l.Owner, ct)} has this checked out, not you.");
        await gitea.UnlockAs(who.Token, who.Login, f.Repo, l.LockId, ct);
        await db.CheckoutNotes.Where(n => n.Repo == f.Repo && n.LockId == l.LockId).ExecuteDeleteAsync(ct);
        ActivityLog.Add(db, "checkout", who.Login, f.Repo, $"{who.Login} undid the check out of {f.Name}", f.Id, f.Number, f.Path);
        await db.SaveChangesAsync(ct);
        await locks.Refresh(f.Repo, ct);
    }

    // Check in, step 1: upload and check

    public async Task<InspectResult> Inspect(ClaimsPrincipal user, string? repo, IReadOnlyList<IFormFile> files, CancellationToken ct)
    {
        var u = await staging.Save(user.User(), files, ct);
        return await Describe(user.User(), _o.CanonicalRepo(repo), u, ct);
    }

    public async Task<InspectResult> Describe(string login, string repo, StagedUpload u, CancellationToken ct)
    {
        var rules = await Rules(repo, ct);
        var all = await Fresh(repo, ct);
        var mine = all.Where(l => Same(l.Owner, login)).ToList();
        var minePaths = mine.Select(l => l.Path.ToLower()).ToList();
        var mineFiles = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && minePaths.Contains(f.Path.ToLower()))
            .ToListAsync(ct);
        var lowerNames = u.Files.Where(f => UploadChecks.IsCad(f.Name)).Select(f => f.Name.ToLower()).ToList();
        var sameName = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && lowerNames.Contains(f.Name.ToLower()))
            .ToListAsync(ct);
        var items = new List<StagedItemDto>();
        foreach (var s in u.Files)
        {
            if (!UploadChecks.IsCad(s.Name))
            {
                items.Add(new StagedItemDto(s.Name, s.Size, s.Sha256, s.FromZip, "blocked", null, null, "other", null, null,
                    [new(false, "Only parts, assemblies, drawings and Pack and Go zips can be checked in here.")], null));
                continue;
            }
            var kind = VaultPaths.KindFromPath(s.Name);
            var match = mineFiles.Where(f => Same(f.Name, s.Name)).ToList();
            if (match.Count == 1)
            {
                var f = match[0];
                var v = await Latest(f, ct);
                var checks = UploadChecks.Cad(s.Name, s.Size, s.Sha256, f.Name, v.LfsOid);
                items.Add(new StagedItemDto(s.Name, s.Size, s.Sha256, s.FromZip, "update", f.Id, f.Path, f.Kind, f.Number, VaultPaths.Folder(f.Path),
                    checks, Card(MetaOf(v))));
                continue;
            }
            var lines = new List<CheckLine>();
            var existing = sameName.Where(f => Same(f.Name, s.Name)).ToList();
            if (existing.Count > 0)
            {
                var f = existing[0];
                var l = LockOn(all, f.Path);
                lines.Add(new(false, l == null
                    ? $"{f.Name} is already in the vault at {VaultPaths.Folder(f.Path)}. Check it out first, then upload it again."
                    : $"{f.Name} is checked out by {await Name(l.Owner, ct)}. Ask them to check it in first."));
                items.Add(new StagedItemDto(s.Name, s.Size, s.Sha256, s.FromZip, "blocked", f.Id, f.Path, f.Kind, f.Number, null, lines, null));
                continue;
            }
            var number = rules.NumberFromName(Path.GetFileNameWithoutExtension(s.Name));
            var folder = await SuggestFolder(repo, rules, number, kind, ct);
            lines.Add(number != null
                ? new(true, $"The name starts with the number {number}.")
                : kind == "drawing"
                    ? new(false, $"Save the drawing with the number of its part first, like {rules.Example()} Bracket.SLDDRW.")
                    : new(true, "It gets a part number when you check it in."));
            lines.Add(s.Size >= UploadChecks.MinCadBytes ? new(true, "The file has content.") : new(false, "The file is empty or broken. Save it again in SOLIDWORKS."));
            if (number != null && await NumberProblem(repo, rules, number, kind, login, ct) is { } np) lines.Add(new(false, np));
            var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Name"] = number == null ? Path.GetFileNameWithoutExtension(s.Name).Trim() : Path.GetFileNameWithoutExtension(s.Name)[number.Length..].Trim(' ', '-', '_'),
            };
            items.Add(new StagedItemDto(s.Name, s.Size, s.Sha256, s.FromZip, "new", null, null, kind, number, folder, lines,
                new CardDto(props, kind == "drawing" ? [] : [new CardConfig("Default", new())], [])));
        }
        var uploaded = items.Where(i => i.FileId != null && i.Role == "update").Select(i => i.FileId!.Value).ToHashSet();
        var list = new List<MineDto>();
        foreach (var f in mineFiles.Where(f => f.Kind != "other").OrderBy(f => f.Path))
        {
            var v = await Latest(f, ct);
            list.Add(new MineDto(f.Id, f.Path, f.Name, f.Kind, f.Number, uploaded.Contains(f.Id), Card(MetaOf(v))));
        }
        return new InspectResult(u.Id, items, list);
    }

    // Lists what you have checked out with their cards, for a card only check in.
    public async Task<InspectResult> Mine(ClaimsPrincipal user, string? repo, CancellationToken ct) =>
        await Describe(user.User(), _o.CanonicalRepo(repo), new StagedUpload("", user.User(), DateTimeOffset.UtcNow, []), ct);

    private static CardDto Card(JsonObject? meta)
    {
        if (meta == null) return new CardDto(new(), [], []);
        var (file, configs) = WebCard.Values(meta);
        var refs = meta["references"] is JsonArray ra
            ? ra.OfType<JsonObject>().Select(r => new MetaRef(r["path"]?.ToString() ?? "", r["configuration"]?.ToString(),
                r["quantity"] is JsonValue q && q.TryGetValue<int>(out var qi) ? qi : null)).Where(r => r.Path.Length > 0).ToList()
            : [];
        var masses = meta["configurations"] is JsonArray cm
            ? cm.OfType<JsonObject>().ToDictionary(c => c["name"]?.ToString() ?? "", c => c["mass"] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : (decimal?)null)
            : [];
        return new CardDto(file, configs.Select(c => new CardConfig(c.Key, new Dictionary<string, string>(c.Value), null, masses.GetValueOrDefault(c.Key))).ToList(), refs);
    }

    private async Task<string?> SuggestFolder(string repo, CardRules rules, string? number, string kind, CancellationToken ct)
    {
        if (number == null) return null;
        if (kind == "drawing")
        {
            var model = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && f.Number == number && f.Kind != "drawing")
                .Select(f => f.Path).FirstOrDefaultAsync(ct);
            if (model != null) return VaultPaths.Folder(model);
        }
        var parsed = NumberService.Parse(rules.Settings, number);
        var sub = parsed == null ? null : rules.Settings.Subsystems.FirstOrDefault(s => Same(s.Code, parsed.Value.Sub));
        return sub?.Folder;
    }

    private async Task<string?> NumberProblem(string repo, CardRules rules, string number, string kind, string login, CancellationToken ct)
    {
        var res = await db.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.Number == number && r.ReleasedAt == null, ct);
        if (res != null && !Same(res.ReservedBy, login) && res.UsedByFileId == null)
            return $"The number {number} was given to {await Name(res.ReservedBy, ct)}. Use New file to get your own.";
        if (kind != "drawing")
        {
            var used = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && f.Number == number && f.Kind != "drawing")
                .Select(f => f.Path).FirstOrDefaultAsync(ct);
            if (used != null) return $"The number {number} is already used by {VaultPaths.FileName(used)}. Use New file to get a new number.";
        }
        return null;
    }

    private async Task<string> CheckFolder(string repo, string? folder, CancellationToken ct)
    {
        var f = (folder ?? "").Replace('\\', '/').Trim().Trim('/');
        if (f.Length == 0) throw new PortalProblem(400, "Pick a folder for the new file.");
        var parts = f.Split('/');
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.StartsWith('.')) || Same(parts[0], _o.ArchiveDir))
            throw new PortalProblem(400, $"{f} cannot hold CAD files.");
        var known = await indexer.Folders(repo, ct);
        var hit = known.FirstOrDefault(k => Same(k, f));
        if (hit == null) throw new PortalProblem(400, $"There is no folder {f} in the vault.");
        return hit;
    }

    // Check in, step 2: make the check in

    public async Task<CheckInResult> CheckIn(ClaimsPrincipal user, string? repoName, CheckInRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Comment)) throw new PortalProblem(400, "Add a comment that says what you changed.");
        if (req.Items.Count == 0) throw new PortalProblem(400, "Pick at least one file to check in.");
        var repo = _o.CanonicalRepo(repoName);
        var who = await users.Get(user, ct);
        var rules = await Rules(repo, ct);
        var upload = string.IsNullOrEmpty(req.UploadId) ? null : await staging.Load(who.Login, req.UploadId, ct);
        var all = await Fresh(repo, ct);
        var changes = new List<TreeChange>();
        var problems = new List<string>();
        var lockIds = new List<LockMirror>();
        var revise = new List<string>();
        var sent = new List<(string Path, string? Oid, long Size, string? File)>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var materials = await Materials(repo, ct);

        foreach (var item in req.Items)
        {
            StagedFile? staged = null;
            if (item.Name != null)
            {
                if (upload == null) throw new PortalProblem(400, "Upload the files first.");
                staged = upload.Files.FirstOrDefault(s => s.Name == item.Name) ?? throw new PortalProblem(400, $"{item.Name} is not in the upload.");
                if (!UploadChecks.IsCad(staged.Name)) throw new PortalProblem(400, $"{staged.Name} is not a SOLIDWORKS file.");
            }
            string path;
            JsonObject? previous = null;
            if (item.FileId is long id)
            {
                var f = await LiveFile(id, ct);
                if (f.Repo != repo) throw new PortalProblem(400, "That file is in another vault.");
                var l = LockOn(all, f.Path);
                if (l == null || !Same(l.Owner, who.Login))
                {
                    problems.Add(l == null ? $"{f.Name}: check it out first." : $"{f.Name} is checked out by {await Name(l.Owner, ct)}.");
                    continue;
                }
                lockIds.Add(l);
                if (f.State == FileState.Revising && f.Number != null) revise.Add(f.Number);
                var v = await Latest(f, ct);
                previous = MetaOf(v);
                path = f.Path;
                if (staged != null)
                {
                    problems.AddRange(UploadChecks.Cad(staged.Name, staged.Size, staged.Sha256, f.Name, v.LfsOid).Where(c => !c.Ok)
                        .Select(c => $"{f.Name}: {c.Text}"));
                    sent.Add((path, staged.Sha256, staged.Size, staged.Name));
                }
                else if (v.LfsOid == null) problems.Add($"{f.Name}: upload the file.");
            }
            else
            {
                if (staged == null) throw new PortalProblem(400, "A new file needs its upload.");
                var kind = VaultPaths.KindFromPath(staged.Name);
                var fileName = staged.Name;
                var sub = rules.Settings.Subsystems.FirstOrDefault(s => Same(s.Code, item.Subsystem ?? ""));
                if (rules.NumberFromName(Path.GetFileNameWithoutExtension(staged.Name)) == null)
                {
                    if (kind == "drawing")
                    {
                        problems.Add($"{staged.Name}: save the drawing with the number of its part first, like {rules.Example()} Bracket.SLDDRW.");
                        continue;
                    }
                    var newName = (item.NewName ?? Path.GetFileNameWithoutExtension(staged.Name)).Trim();
                    if (sub == null) { problems.Add($"{staged.Name}: pick a subsystem, so it can get a part number."); continue; }
                    if (newName.Length == 0) { problems.Add($"{staged.Name}: type a name."); continue; }
                    fileName = $"{await NumberFor(who.Login, sub.Code, kind, newName, ct)} {newName}{Path.GetExtension(staged.Name)}";
                    Staging.CleanName(fileName);
                }
                var folder = await CheckFolder(repo, string.IsNullOrWhiteSpace(item.Folder) ? sub?.Folder : item.Folder, ct);
                path = folder + "/" + fileName;
                if (await db.Files.AnyAsync(x => x.Repo == repo && !x.Deleted && x.Path.ToLower() == path.ToLower(), ct))
                {
                    problems.Add($"{staged.Name} is already in {folder}. Check it out to change it.");
                    continue;
                }
                var number = rules.NumberFromName(Path.GetFileNameWithoutExtension(staged.Name));
                if (number != null && await NumberProblem(repo, rules, number, VaultPaths.KindFromPath(path), who.Login, ct) is { } np)
                    problems.Add($"{staged.Name}: {np}");
                if (staged.Size < UploadChecks.MinCadBytes) problems.Add($"{staged.Name}: the file is empty or broken. Save it again in SOLIDWORKS.");
                sent.Add((path, staged.Sha256, staged.Size, staged.Name));
            }
            if (!paths.Add(path)) throw new PortalProblem(400, $"{VaultPaths.FileName(path)} is in the list twice.");

            var meta = WebCard.Build(rules, path, previous, item.Card, who.FullName, materials: materials);
            var (props, configs) = WebCard.Values(meta);
            problems.AddRange(WebCard.Check(rules, path, props, configs));
            problems.AddRange(MaterialProblems(path, meta, materials, previous));
            if (await SchemaProblem(repo, meta, path, ct) is { } sp) problems.Add(sp);
            changes.Add(new TreeChange(VaultPaths.CadToMeta(path), Encoding.UTF8.GetBytes(WebCard.ToText(meta))));

        }
        if (problems.Count > 0) throw new PortalProblem(409, string.Join("\n", problems.Distinct()));

        foreach (var s in sent.Where(s => s.File != null))
        {
            await gitea.LfsUpload(who.Token, who.Login, repo, s.Oid!, s.Size, staging.FilePath(upload!, s.File!), ct);
            changes.Add(new TreeChange(s.Path, Pointer(s.Oid!, s.Size)));
        }
        var options = lockIds.Select(l => "pdm-lock=" + l.LockId).Concat(revise.Distinct().Select(n => "pdm-revise=" + n));
        var sha = await committer.Commit(repo, who, req.Comment.Trim(), changes, options, ct);

        await AfterPush(who, repo, req.KeepCheckedOut ? [] : lockIds, ct);
        if (upload != null) staging.Delete(upload.Id);
        return new CheckInResult(sha, await Result(repo, paths, ct));
    }

    private async Task AfterPush(UserGitea.Who who, string repo, IEnumerable<LockMirror> release, CancellationToken ct)
    {
        foreach (var l in release)
        {
            try { await gitea.UnlockAs(who.Token, who.Login, repo, l.LockId, ct); }
            catch (Exception ex) when (ex is GiteaException or PortalProblem)
            {
                log.LogWarning(ex, "Could not undo the check out of {Path} after a web check in", l.Path);
            }
            await db.CheckoutNotes.Where(n => n.Repo == repo && n.LockId == l.LockId).ExecuteDeleteAsync(ct);
        }
        var r = await indexer.Run(repo, false, ct);
        if (r.Error != null) log.LogWarning("Index after a web check in failed: {Error}", r.Error);
        await locks.Refresh(repo, ct);
    }

    private async Task<List<CheckedInFile>> Result(string repo, IEnumerable<string> paths, CancellationToken ct)
    {
        var lower = paths.Select(p => p.ToLower()).ToList();
        var files = await db.Files.AsNoTracking().Where(f => f.Repo == repo && !f.Deleted && lower.Contains(f.Path.ToLower()))
            .Select(f => new { f.Id, f.Path, f.LatestVersionId }).ToListAsync(ct);
        var result = new List<CheckedInFile>();
        foreach (var p in paths)
        {
            var f = files.FirstOrDefault(x => Same(x.Path, p));
            var oid = f == null ? null : await db.Versions.Where(v => v.Id == f.LatestVersionId).Select(v => v.LfsOid).FirstOrDefaultAsync(ct);
            result.Add(new CheckedInFile(f?.Id, p, oid));
        }
        return result;
    }

    // New part or assembly: a number, and the team's empty file under the right name.
    public async Task<NewFileResult> NewFile(ClaimsPrincipal user, string? repoName, NewFileRequest req, CancellationToken ct)
    {
        var repo = _o.CanonicalRepo(repoName);
        var kind = (req.Kind ?? "").Trim().ToLowerInvariant();
        if (kind is not ("part" or "assembly")) throw new PortalProblem(400, "Pick a part or an assembly.");
        var name = (req.Name ?? "").Trim();
        if (name.Length == 0) throw new PortalProblem(400, "Type a name.");
        var rules = await Rules(repo, ct);
        var sub = rules.Settings.Subsystems.FirstOrDefault(s => Same(s.Code, req.Subsystem ?? "")) ?? throw new PortalProblem(400, "Pick a subsystem.");
        var ext = kind == "part" ? ".SLDPRT" : ".SLDASM";
        Staging.CleanName(name + ext);
        var number = await NumberFor(user.User(), sub.Code, kind, name, ct);
        var fileName = $"{number} {name}{ext}";
        return new NewFileResult(number, fileName, sub.Folder,
            $"/api/new-file/blank?kind={kind}&name={Uri.EscapeDataString(fileName)}" + (repoName == null ? "" : $"&repo={Uri.EscapeDataString(repoName)}"));
    }

    public static string BlankName(string kind) => kind == "assembly" ? "6147 New Assembly.sldasm.blank" : "6147 New Part.sldprt.blank";

    // Change only the data card. No check out needed, unless someone else has the file.
    public async Task<CheckInResult> SaveCard(ClaimsPrincipal user, long fileId, CardEdit card, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        if (f.Kind == "other") throw new PortalProblem(409, "Only parts, assemblies and drawings have a data card.");
        var who = await users.Get(user, ct);
        var l = LockOn(await Fresh(f.Repo, ct), f.Path);
        if (l != null && !Same(l.Owner, who.Login))
            throw new PortalProblem(409, $"{await Name(l.Owner, ct)} has this checked out. Ask them to check it in first.");
        var rules = await Rules(f.Repo, ct);
        var materials = await Materials(f.Repo, ct);
        var v = await Latest(f, ct);
        var meta = WebCard.Build(rules, f.Path, MetaOf(v), card, who.FullName, materials: materials);
        var (props, configs) = WebCard.Values(meta);
        var problems = WebCard.Check(rules, f.Path, props, configs).Concat(MaterialProblems(f.Path, meta, materials, MetaOf(v))).ToList();
        if (await SchemaProblem(f.Repo, meta, f.Path, ct) is { } sp) problems.Add(sp);
        if (problems.Count > 0) throw new PortalProblem(409, string.Join("\n", problems));
        var options = new List<string>();
        if (l != null) options.Add("pdm-lock=" + l.LockId);
        if (f.State == FileState.Revising && f.Number != null) options.Add("pdm-revise=" + f.Number);
        var sha = await committer.Commit(f.Repo, who, $"Update the data card of {f.Name}",
            [new TreeChange(VaultPaths.CadToMeta(f.Path), Encoding.UTF8.GetBytes(WebCard.ToText(meta)))], options, ct);
        await AfterPush(who, f.Repo, [], ct);
        return new CheckInResult(sha, await Result(f.Repo, [f.Path], ct));
    }

    // Roll back, restore, copy, move

    public async Task<CheckInResult> Rollback(ClaimsPrincipal user, long fileId, RollbackRequest req, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        var who = await users.Get(user, ct);
        var l = LockOn(await Fresh(f.Repo, ct), f.Path);
        if (l == null || !Same(l.Owner, who.Login)) throw new PortalProblem(409, "Check out the file first, then roll it back.");
        var v = await db.Versions.AsNoTracking().Include(x => x.Commit).FirstOrDefaultAsync(x => x.Id == req.VersionId && x.FileId == fileId, ct)
            ?? throw new PortalProblem(404, "That version was not found.");
        if (v.Change == "D" || v.LfsOid == null || v.LfsSize == null) throw new PortalProblem(409, "That version has no file to go back to.");
        if (v.Id == f.LatestVersionId) throw new PortalProblem(409, "That is already the newest version.");
        var rules = await Rules(f.Repo, ct);
        var meta = WebCard.Build(rules, f.Path, MetaOf(v), null, who.FullName);
        var changes = new List<TreeChange>
        {
            new(f.Path, Pointer(v.LfsOid, v.LfsSize.Value)),
            new(VaultPaths.CadToMeta(f.Path), Encoding.UTF8.GetBytes(WebCard.ToText(meta))),
        };
        var comment = string.IsNullOrWhiteSpace(req.Comment) ? $"Roll back {f.Name} to the version from {v.Commit.Date:yyyy-MM-dd}" : req.Comment.Trim();
        var options = new List<string> { "pdm-lock=" + l.LockId };
        if (f.State == FileState.Revising && f.Number != null) options.Add("pdm-revise=" + f.Number);
        var sha = await committer.Commit(f.Repo, who, comment, changes, options, ct);
        await AfterPush(who, f.Repo, req.KeepCheckedOut ? [] : [l], ct);
        return new CheckInResult(sha, await Result(f.Repo, [f.Path], ct));
    }

    public async Task<CheckInResult> Restore(ClaimsPrincipal user, long fileId, RestoreRequest req, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fileId, ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (!f.Deleted || f.DeletedCommitId == null) throw new PortalProblem(409, "That file is not deleted.");
        var who = await users.Get(user, ct);
        var rules = await Rules(f.Repo, ct);
        var together = await db.Files.AsNoTracking().Where(x => x.Repo == f.Repo && x.Deleted && x.DeletedCommitId == f.DeletedCommitId && x.Kind != "other")
            .ToListAsync(ct);
        var changes = new List<TreeChange>();
        var paths = new List<string>();
        foreach (var d in together.OrderBy(x => x.Path))
        {
            if (await db.Files.AnyAsync(x => x.Repo == f.Repo && !x.Deleted && x.Path.ToLower() == d.Path.ToLower(), ct))
            {
                if (d.Id == f.Id) throw new PortalProblem(409, $"A file named {d.Name} is in that folder again. Rename or delete it first.");
                continue;
            }
            var v = await db.Versions.AsNoTracking().Where(x => x.FileId == d.Id && x.Change != "D" && x.LfsOid != null)
                .OrderByDescending(x => x.Seq).FirstOrDefaultAsync(ct);
            if (v?.LfsOid == null || v.LfsSize == null) continue;
            var meta = WebCard.Build(rules, d.Path, MetaOf(v), null, who.FullName);
            changes.Add(new TreeChange(d.Path, Pointer(v.LfsOid, v.LfsSize.Value)));
            changes.Add(new TreeChange(VaultPaths.CadToMeta(d.Path), Encoding.UTF8.GetBytes(WebCard.ToText(meta))));
            paths.Add(d.Path);
        }
        if (changes.Count == 0) throw new PortalProblem(409, "There is nothing left to restore from that deletion.");
        var comment = string.IsNullOrWhiteSpace(req.Comment)
            ? paths.Count == 1 ? $"Restore {VaultPaths.FileName(paths[0])}" : $"Restore {paths.Count} files"
            : req.Comment.Trim();
        var sha = await committer.Commit(f.Repo, who, comment, changes, [], ct);
        await AfterPush(who, f.Repo, [], ct);
        return new CheckInResult(sha, await Result(f.Repo, paths, ct));
    }

    public async Task<CheckInResult> Copy(ClaimsPrincipal user, long fileId, CopyRequest req, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        if (f.Kind == "other") throw new PortalProblem(409, "Only parts, assemblies and drawings can be copied here.");
        var description = (req.Description ?? "").Trim();
        if (description.Length == 0) throw new PortalProblem(400, "Type a description for the copy.");
        Staging.CleanName(description + ".x");
        var who = await users.Get(user, ct);
        var rules = await Rules(f.Repo, ct);
        var v = await Latest(f, ct);
        if (v.LfsOid == null || v.LfsSize == null) throw new PortalProblem(409, "That file has no content to copy.");
        string number;
        if (f.Kind == "drawing")
        {
            number = f.Number ?? throw new PortalProblem(409, "This drawing has no part number.");
        }
        else
        {
            var parsed = f.Number == null ? null : NumberService.Parse(rules.Settings, f.Number);
            var sub = parsed?.Sub ?? (f.Properties.RootElement.TryGetProperty("Subsystem", out var s) ? s.GetString() : null)
                ?? throw new PortalProblem(409, "This part has no subsystem, so it cannot get a new number.");
            number = (await numbers.Reserve(who.Login, sub, f.Kind, description, ct)).Number;
        }
        var name = $"{number} {description}{Path.GetExtension(f.Name)}";
        var path = VaultPaths.Folder(f.Path) is { Length: > 0 } folder ? folder + "/" + name : name;
        if (await db.Files.AnyAsync(x => x.Repo == f.Repo && !x.Deleted && x.Path.ToLower() == path.ToLower(), ct))
            throw new PortalProblem(409, $"{name} is already in that folder. Pick another description.");
        var forced = new Dictionary<string, string> { ["Number"] = number, ["Name"] = description, ["Designer"] = who.FullName, ["Revision"] = "", ["State"] = "" };
        var meta = WebCard.Build(rules, path, MetaOf(v), null, who.FullName, forced);
        var changes = new List<TreeChange>
        {
            new(path, Pointer(v.LfsOid, v.LfsSize.Value)),
            new(VaultPaths.CadToMeta(path), Encoding.UTF8.GetBytes(WebCard.ToText(meta))),
        };
        var sha = await committer.Commit(f.Repo, who, $"Copy {f.Name} as {name}", changes, [], ct);
        await AfterPush(who, f.Repo, [], ct);
        return new CheckInResult(sha, await Result(f.Repo, [path], ct));
    }

    public async Task<CheckInResult> Move(ClaimsPrincipal user, long fileId, MoveRequest req, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        if (f.Kind == "other") throw new PortalProblem(409, "Only parts, assemblies and drawings are moved here.");
        var who = await users.Get(user, ct);
        var l = LockOn(await Fresh(f.Repo, ct), f.Path);
        if (l == null || !Same(l.Owner, who.Login)) throw new PortalProblem(409, "Check out the file first, then move it.");
        var used = await queries.WhereUsed(fileId, null, ct);
        var rules = await Rules(f.Repo, ct);
        var folder = await CheckFolder(f.Repo, req.Folder, ct);
        var name = f.Name;
        var description = req.Description?.Trim();
        if (!string.IsNullOrEmpty(description))
        {
            name = f.Number != null ? $"{f.Number} {description}{Path.GetExtension(f.Name)}" : description + Path.GetExtension(f.Name);
            Staging.CleanName(name);
        }
        var path = folder + "/" + name;
        if (path == f.Path) throw new PortalProblem(409, "That is where the file is now.");
        if (!Same(path, f.Path) && await db.Files.AnyAsync(x => x.Repo == f.Repo && !x.Deleted && x.Path.ToLower() == path.ToLower(), ct))
            throw new PortalProblem(409, $"{name} is already in {folder}.");
        var v = await Latest(f, ct);
        if (v.LfsOid == null || v.LfsSize == null) throw new PortalProblem(409, "That file has no content to move.");
        var edit = string.IsNullOrEmpty(description) ? null : new CardEdit(new() { ["Name"] = description }, null, null);
        var meta = WebCard.Build(rules, path, MetaOf(v), edit, who.FullName);
        var (props, configs) = WebCard.Values(meta);
        var problems = WebCard.Check(rules, path, props, configs);
        if (problems.Count > 0) throw new PortalProblem(409, string.Join("\n", problems));
        var changes = new List<TreeChange>
        {
            new(f.Path, null),
            new(VaultPaths.CadToMeta(f.Path), null),
            new(path, Pointer(v.LfsOid, v.LfsSize.Value)),
            new(VaultPaths.CadToMeta(path), Encoding.UTF8.GetBytes(WebCard.ToText(meta))),
        };
        // Files that use it point to the new place on their cards, so where used and the BOM stay right.
        foreach (var parentId in used.Select(u => u.FileId).Distinct())
        {
            var parent = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == parentId && !x.Deleted, ct);
            if (parent == null) continue;
            var pm = MetaOf(await Latest(parent, ct));
            if (pm?["references"] is not JsonArray refs) continue;
            foreach (var r in refs.OfType<JsonObject>())
                if (Same(r["path"]?.ToString() ?? "", f.Path)) r["path"] = path;
            changes.Add(new TreeChange(VaultPaths.CadToMeta(parent.Path), Encoding.UTF8.GetBytes(WebCard.ToText(pm))));
        }
        var sha = await committer.Commit(f.Repo, who, $"Move {f.Name} to {path}", changes, ["pdm-lock=" + l.LockId], ct);
        await AfterPush(who, f.Repo, [l], ct);
        return new CheckInResult(sha, await Result(f.Repo, [path], ct));
    }

    // Release from the website: the card gets the revision, then the release is made and the student uploads the exports.

    public async Task<ReleasePlan> PlanRelease(ClaimsPrincipal user, long fileId, CancellationToken ct)
    {
        var (plan, _, _) = await Plan(user.User(), fileId, ct);
        return plan;
    }

    private async Task<(ReleasePlan Plan, List<PdmFile> Members, CardRules Rules)> Plan(string login, long fileId, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        if (string.IsNullOrEmpty(f.Number)) throw new PortalProblem(409, "This file has no part number, so it cannot be released.");
        var rules = await Rules(f.Repo, ct);
        var last = await db.Releases.AsNoTracking().Where(r => r.Repo == f.Repo && r.Number == f.Number)
            .OrderByDescending(r => r.ReleasedAt).Select(r => r.Revision).FirstOrDefaultAsync(ct);
        var rev = Revisions.Next(last, rules.Settings.RevFirst, rules.Settings.RevSkip);
        var members = new List<PdmFile> { f };
        if (f.Kind == "drawing")
        {
            var model = await db.Files.AsNoTracking().AnyAsync(x => x.Repo == f.Repo && !x.Deleted && x.Number == f.Number && x.Kind != "drawing", ct);
            if (model) throw new PortalProblem(409, "Release the part or assembly. Its drawings are released with it.");
        }
        else
        {
            var drawings = await workflow.ReleaseDrawings(fileId, ct);
            var lower = drawings.Select(d => d.ToLower()).ToList();
            members.AddRange(await db.Files.AsNoTracking().Where(x => x.Repo == f.Repo && !x.Deleted && lower.Contains(x.Path.ToLower()))
                .OrderBy(x => x.Path).ToListAsync(ct));
        }
        var all = await Fresh(f.Repo, ct);
        var problems = new List<string>();
        var current = await db.Releases.AsNoTracking().Where(r => r.Repo == f.Repo && r.Number == f.Number && r.RevisedAt == null)
            .OrderByDescending(r => r.ReleasedAt).FirstOrDefaultAsync(ct);
        var metas = new List<(PdmFile File, JsonObject Meta)>();
        foreach (var m in members)
        {
            var l = LockOn(all, m.Path);
            if (l != null && !Same(l.Owner, login)) problems.Add($"{m.Name} is checked out by {await Name(l.Owner, ct)}. Ask them to check it in first.");
            var v = await Latest(m, ct);
            if (current != null && m.Id == f.Id && v.Commit.Sha == current.CommitSha)
                problems.Add($"Revision {current.Revision} already covers this version. Check in your changes first.");
            var meta = WebCard.Build(rules, m.Path, MetaOf(v), null, "", new Dictionary<string, string> { ["Revision"] = rev, ["State"] = "Released" });
            var (props, configs) = WebCard.Values(meta);
            problems.AddRange(WebCard.Check(rules, m.Path, props, configs, release: true));
            metas.Add((m, meta));
        }
        var exports = Exports(f.Number + " " + rev, rev, metas);
        return (new ReleasePlan(rev, members.Select(m => m.Path).ToList(), problems.Distinct().ToList(), exports), members, rules);
    }

    // The shop files a release needs, named like the add-in names them (addin/Pdm.AddIn/Ui/ReleaseJobs.cs).
    private static List<ReleaseExport> Exports(string prefix, string rev, List<(PdmFile File, JsonObject Meta)> members)
    {
        var exports = new List<ReleaseExport>();
        var drawingIndex = 0;
        foreach (var (m, meta) in members)
        {
            var (props, configs) = WebCard.Values(meta);
            if (m.Kind == "drawing")
            {
                drawingIndex++;
                exports.Add(new ReleaseExport($"{prefix} Drawing {drawingIndex}.pdf", "pdf", m.Path, null,
                    $"Open {m.Name}, type {rev} in its Revision property (File, Properties), then File, Save As, Adobe Portable Document Format (*.pdf)."));
                continue;
            }
            foreach (var c in configs.DefaultIfEmpty(new("", new Dictionary<string, string>())))
            {
                var safe = System.Text.RegularExpressions.Regex.Replace(c.Key, "[^a-zA-Z0-9._ -]", "_");
                var name = c.Key.Length == 0 ? prefix : prefix + " " + safe;
                var process = (c.Value.TryGetValue("Process", out var cp) && !string.IsNullOrWhiteSpace(cp) ? cp : props.GetValueOrDefault("Process")) ?? "";
                var where = c.Key.Length == 0 ? "" : $" with configuration {c.Key} active";
                exports.Add(new ReleaseExport(name + ".step", "step", m.Path, c.Key, $"Open {m.Name}{where}, then File, Save As, STEP AP214 (*.step)."));
                if (m.Kind == "part" && process is "CNC router" or "Laser")
                    exports.Add(new ReleaseExport(name + ".dxf", "dxf", m.Path, c.Key,
                        $"Open {m.Name}{where}. For sheet metal, right click the Flat Pattern and pick Export to DXF/DWG. Otherwise pick the face to cut, then File, Save As, DXF (*.dxf)."));
                if (m.Kind == "part" && process == "3D print")
                    exports.Add(new ReleaseExport(name + ".stl", "stl", m.Path, c.Key, $"Open {m.Name}{where}, then File, Save As, STL (*.stl)."));
            }
        }
        return exports;
    }

    // What an existing release still needs, so a release made on the website can get its files later.
    public async Task<List<ReleaseExport>> ReleaseExports(long releaseId, CancellationToken ct)
    {
        var r = await db.Releases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == releaseId, ct) ?? throw new PortalProblem(404, "That release was not found.");
        var paths = r.DrawingPaths.Prepend(r.Path).Select(p => p.ToLower()).ToList();
        var versions = await db.Versions.AsNoTracking().Include(v => v.File).Include(v => v.Commit)
            .Where(v => v.Repo == r.Repo && paths.Contains(v.Path.ToLower()) && v.Change != "D")
            .ToListAsync(ct);
        var commit = await db.Commits.AsNoTracking().FirstOrDefaultAsync(c => c.Repo == r.Repo && c.Sha == r.CommitSha, ct)
            ?? throw new PortalProblem(409, "The release check in is not indexed.");
        var members = new List<(PdmFile, JsonObject)>();
        foreach (var p in r.DrawingPaths.Prepend(r.Path))
        {
            var v = versions.Where(x => Same(x.Path, p) && x.Seq <= commit.Seq).OrderByDescending(x => x.Seq).FirstOrDefault();
            if (v != null && MetaOf(v) is { } meta) members.Add((v.File, meta));
        }
        return Exports(r.Number + " " + r.Revision, r.Revision, members);
    }

    public async Task<WebReleaseResult> Release(ClaimsPrincipal user, long fileId, WebReleaseRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Comment)) throw new PortalProblem(400, "Add a comment that says what this release is for.");
        var who = await users.Get(user, ct);
        var (plan, members, rules) = await Plan(who.Login, fileId, ct);
        if (plan.Problems.Count > 0) throw new PortalProblem(409, string.Join("\n", plan.Problems));
        var changes = new List<TreeChange>();
        var mine = await db.Locks.AsNoTracking().Where(l => l.Repo == members[0].Repo && l.Owner == who.Login).ToListAsync(ct);
        foreach (var m in members)
        {
            var v = await Latest(m, ct);
            var meta = WebCard.Build(rules, m.Path, MetaOf(v), null, who.FullName,
                new Dictionary<string, string> { ["Revision"] = plan.Revision, ["State"] = "Released" });
            if (await SchemaProblem(m.Repo, meta, m.Path, ct) is { } sp) throw new PortalProblem(409, sp);
            changes.Add(new TreeChange(VaultPaths.CadToMeta(m.Path), Encoding.UTF8.GetBytes(WebCard.ToText(meta))));
        }
        var options = new List<string> { "pdm-release" };
        options.AddRange(mine.Where(l => members.Any(m => Same(m.Path, l.Path))).Select(l => "pdm-lock=" + l.LockId));
        var file = members[0];
        string sha;
        try
        {
            sha = await committer.Commit(file.Repo, who, $"Release {file.Number} rev {plan.Revision}: {req.Comment.Trim()}", changes, options, ct);
        }
        catch (PortalProblem p) when (p.Status == 409 && p.Message.StartsWith("Nothing changed", StringComparison.Ordinal))
        {
            sha = (await Latest(file, ct)).Commit.Sha;
        }
        await AfterPush(who, file.Repo, [], ct);
        // Shop files are optional on the website, so the release does not wait for them.
        var release = await workflow.Release(who.Login, file.Id, sha, req.Comment, ct, plan.Revision, exportPending: true, waitForExports: false);
        return new WebReleaseResult(QueryService.ToDto(release), plan.Exports);
    }

    // Ask someone to check in, and notifications

    public async Task Ask(ClaimsPrincipal user, long fileId, string? message, CancellationToken ct)
    {
        var f = await LiveFile(fileId, ct);
        var me = user.User();
        var l = LockOn(await Fresh(f.Repo, ct), f.Path) ?? throw new PortalProblem(409, "Nobody has this checked out now. You can check it out.");
        if (Same(l.Owner, me)) throw new PortalProblem(409, "You have this checked out yourself.");
        var since = DateTimeOffset.UtcNow.AddHours(-1);
        if (await db.Notifications.AnyAsync(n => n.User == l.Owner && n.From == me && n.Type == "ask" && n.FileId == f.Id && n.CreatedAt > since && n.ReadAt == null, ct))
            return;
        var text = $"{await Name(me, ct)} asks you to check in {f.Name}" + (string.IsNullOrWhiteSpace(message) ? "." : $": {message.Trim()[..Math.Min(message.Trim().Length, 300)]}");
        await Notify(l.Owner, "ask", me, f.Repo, f.Id, f.Path, text, ct);
        ActivityLog.Add(db, "ask", me, f.Repo, $"{me} asked {l.Owner} to check in {f.Name}", f.Id, f.Number, f.Path);
        await db.SaveChangesAsync(ct);
    }

    public async Task Notify(string to, string type, string from, string repo, long? fileId, string? path, string text, CancellationToken ct)
    {
        db.Notifications.Add(new Notification
        {
            User = to, Type = type, From = from, Repo = repo, FileId = fileId, Path = path, Text = text, CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        hub.Publish(new PortalEvent("notify", repo, from, path, null, text, new { to }));
    }

    public async Task<List<NotificationDto>> Notifications(ClaimsPrincipal user, CancellationToken ct)
    {
        var me = user.User();
        // A request to check in is done once the file is no longer checked out by you.
        var held = await db.Locks.AsNoTracking().Where(l => l.Owner == me).Select(l => l.Path.ToLower()).ToListAsync(ct);
        await db.Notifications.Where(n => n.User == me && n.Type == "ask" && n.ReadAt == null && n.Path != null && !held.Contains(n.Path.ToLower()))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
        var rows = await db.Notifications.AsNoTracking().Where(n => n.User == me).OrderByDescending(n => n.Id).Take(50).ToListAsync(ct);
        var names = await membership.DisplayNames(ct);
        return rows.Select(n => new NotificationDto(n.Id, n.Type, n.From, names.GetValueOrDefault(n.From), n.FileId, n.Path, n.Text,
            n.CreatedAt, n.ReadAt != null)).ToList();
    }

    public async Task MarkRead(ClaimsPrincipal user, CancellationToken ct)
    {
        var me = user.User();
        await db.Notifications.Where(n => n.User == me && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
    }
}

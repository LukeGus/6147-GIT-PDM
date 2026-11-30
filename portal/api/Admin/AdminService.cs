using System.Security.Cryptography;
using System.Text.Json;
using MaterialCatalog = Frc6147.Pdm.Core.Vault.MaterialCatalog;
using MaterialProfile = Frc6147.Pdm.Core.Vault.MaterialProfile;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Auth;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Admin;

public sealed record MaterialsDto(string? Sha, List<MaterialProfile> Profiles);

public sealed record UserRow(string Login, string FullName, bool Team, bool Admin, bool Disabled, bool System,
    DateTimeOffset? LastLogin, DateTimeOffset? Created);
public sealed record NewUserRequest(string Login, string FullName, bool Admin);
public sealed record TempPasswordDto(string Login, string Password);
public sealed record SubsystemEdit(string Code, string Name, string? Folder);
public sealed record SettingsDto(int Season, List<SubsystemEdit> Subsystems, string Commit, List<string>? Processes = null);
public sealed record SettingsRequest(int Season, List<SubsystemEdit> Subsystems, List<string>? Processes = null);
public sealed record DeleteFolderRequest(string? Repo, string Path);
public sealed record FolderRequest(string? Repo, string Parent, string Name);
public sealed record CreatedFolder(string Path);
public sealed record StorageDto(long DiskTotal, long DiskFree, long PortalFiles, long VaultSizeOnServer, long CadVersionsSize,
    int CadFiles, int Versions);
public sealed record ClientDto(string User, string Client, string Version, DateTimeOffset LastSeen);

public static partial class TempPassword
{
    // Short plain words, so a temporary password is easy to read out loud in the shop.
    private static readonly string[] Words =
    [
        "ash", "bark", "barn", "bay", "bear", "bean", "beech", "beef", "bench", "berry", "brass", "bread",
        "bush", "card", "cart", "cat", "crab", "desk", "duck", "farm", "fern", "gear", "gem", "grass",
        "hawk", "mash", "neck", "pear", "ram", "red", "track", "wrench",
    ];

    // Three words, so it is never shorter than Gitea's minimum of 12.
    public static string Make() =>
        $"{Word()}-{Word()}-{Word()}-{RandomNumberGenerator.GetInt32(2, 10)}{RandomNumberGenerator.GetInt32(2, 10)}";

    private static string Word() => Words[RandomNumberGenerator.GetInt32(Words.Length)];

    public static bool LooksRight(string p) => Shape().IsMatch(p);

    [GeneratedRegex("^[a-hjkmnp-z]{3,}-[a-hjkmnp-z]{3,}-[a-hjkmnp-z]{3,}-[2-9]{2}$")]
    private static partial Regex Shape();
}

public sealed partial class AdminService(
    PortalDb db, GiteaClient gitea, Membership membership, Indexer indexer, EventHub hub, IOptions<PortalOptions> options)
{
    private readonly PortalOptions _o = options.Value;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,38}$")]
    private static partial Regex LoginRe();

    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex CodeRe();

    public bool IsSystem(string login) =>
        !string.IsNullOrEmpty(_o.SystemUserPrefix) && login.StartsWith(_o.SystemUserPrefix, StringComparison.OrdinalIgnoreCase);

    public async Task<List<UserRow>> Users(CancellationToken ct)
    {
        var all = await gitea.AllUsers(ct);
        var team = (await gitea.TeamMembers(_o.TeamName, ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var admins = (await gitea.TeamMembers(_o.AdminsTeamName, ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all
            .Where(u => team.Contains(u.Login) || admins.Contains(u.Login) || !IsSystem(u.Login))
            .Select(u => new UserRow(u.Login, u.FullName, team.Contains(u.Login) || admins.Contains(u.Login), admins.Contains(u.Login),
                u.ProhibitLogin || !u.Active, IsSystem(u.Login), Real(u.LastLogin), Real(u.Created)))
            .OrderBy(u => u.System).ThenBy(u => u.Disabled).ThenBy(u => u.Login, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Gitea sends year 1 for "never".
    private static DateTimeOffset? Real(DateTimeOffset? t) => t is { Year: > 2000 } ? t : null;

    public async Task<TempPasswordDto> AddUser(string admin, NewUserRequest req, CancellationToken ct)
    {
        var login = (req.Login ?? "").Trim().ToLowerInvariant();
        if (!LoginRe().IsMatch(login))
            throw new PortalProblem(400, "User names are 2 to 39 lower case letters, digits or dashes, like cayden-w.");
        if (IsSystem(login)) throw new PortalProblem(400, $"Names that start with {_o.SystemUserPrefix} are kept for the system.");
        var name = (req.FullName ?? "").Trim();
        if (name.Length is 0 or > 80) throw new PortalProblem(400, "Type the person's name.");
        var pw = TempPassword.Make();
        await gitea.CreateUser(login, name, $"{login}@{_o.UserEmailDomain}", pw, ct);
        await gitea.SetTeamMember(_o.TeamName, login, true, ct);
        if (req.Admin) await gitea.SetTeamMember(_o.AdminsTeamName, login, true, ct);
        membership.Forget(login);
        Log(admin, "user.add", $"{admin} added {name} ({login}){(req.Admin ? " as an admin" : "")}");
        await db.SaveChangesAsync(ct);
        return new TempPasswordDto(login, pw);
    }

    private async Task<GiteaAccount> Person(string login, CancellationToken ct)
    {
        var u = await gitea.Account(login, ct) ?? throw new PortalProblem(404, "That person was not found.");
        if (IsSystem(u.Login)) throw new PortalProblem(400, "System accounts are managed by the setup scripts, not here.");
        return u;
    }

    public async Task SetDisabled(string admin, string login, bool disabled, CancellationToken ct)
    {
        var u = await Person(login, ct);
        if (disabled && u.Login.Equals(admin, StringComparison.OrdinalIgnoreCase))
            throw new PortalProblem(400, "You cannot turn off your own account.");
        await gitea.EditUser(u.Login, new Dictionary<string, object> { ["prohibit_login"] = disabled, ["active"] = true }, ct);
        membership.Forget(u.Login);
        Log(admin, disabled ? "user.disable" : "user.enable",
            disabled ? $"{admin} turned off the account of {u.Login}" : $"{admin} turned the account of {u.Login} back on");
        await db.SaveChangesAsync(ct);
    }

    public async Task<TempPasswordDto> ResetPassword(string admin, string login, CancellationToken ct)
    {
        var u = await Person(login, ct);
        var pw = TempPassword.Make();
        await gitea.EditUser(u.Login, new Dictionary<string, object> { ["password"] = pw, ["must_change_password"] = true }, ct);
        Log(admin, "user.reset", $"{admin} reset the password of {u.Login}");
        await db.SaveChangesAsync(ct);
        return new TempPasswordDto(u.Login, pw);
    }

    private void Log(string user, string type, string text) => ActivityLog.Add(db, type, user, _o.VaultRepo, text);

    public async Task<SettingsDto> Settings(string? repo, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var file = await gitea.ReadText(repo, VaultPaths.SettingsPath, ct)
            ?? throw new PortalProblem(404, "This vault has no settings file yet.");
        using var doc = JsonDocument.Parse(file.Text);
        var s = VaultSettings.Parse(doc.RootElement);
        return new SettingsDto(s.Season, s.Subsystems.Select(x => new SubsystemEdit(x.Code, x.Name, x.Folder)).ToList(), file.Sha,
            ProcessList(doc.RootElement));
    }

    public async Task<MaterialsDto> Materials(string? repo, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var file = await gitea.ReadText(repo, MaterialCatalog.VaultPath, ct);
        return file == null ? new MaterialsDto(null, []) : new MaterialsDto(file.Value.Sha, MaterialCatalog.Parse(file.Value.Text));
    }

    public async Task<MaterialsDto> SaveMaterials(string admin, string adminName, string? repo, MaterialsDto request, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var existing = await Materials(repo, ct);
        if (request.Sha != existing.Sha) throw new PortalProblem(409, "The material library changed. Reload and try again.");
        var error = MaterialCatalog.Validate(request.Profiles);
        if (error != null) throw new PortalProblem(400, error);
        if (existing.Profiles.Any(p => !request.Profiles.Any(x => x.Name == p.Name)))
            throw new PortalProblem(400, "Keep existing profile names so saved parts can still find them.");
        var text = JsonSerializer.Serialize(request.Profiles, MaterialCatalog.Json);
        if (text == JsonSerializer.Serialize(existing.Profiles, MaterialCatalog.Json)) return existing;
        await gitea.CommitFiles(repo, "Update the material library", string.IsNullOrWhiteSpace(adminName) ? admin : adminName,
            $"{admin}@{_o.UserEmailDomain}", [(MaterialCatalog.VaultPath, text + "\n", existing.Sha)], ct);
        await indexer.Run(repo, false, ct);
        return await Materials(repo, ct);
    }

    public static string DefaultFolder(int season, string code, string name) => $"{season}/Robot/{code} {name}";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> FolderWrites = new(StringComparer.OrdinalIgnoreCase);

    public async Task<CreatedFolder> CreateFolder(string user, string fullName, FolderRequest request, CancellationToken ct)
    {
        var repo = _o.CanonicalRepo(request.Repo);
        if (!_o.IsWatched(repo)) throw new PortalProblem(404, "That vault was not found.");
        if (!Frc6147.Pdm.Core.Vault.FolderRules.CanCreateIn(request.Parent) ||
            !Frc6147.Pdm.Core.Vault.FolderRules.ValidName(request.Name))
            throw new PortalProblem(400, "Choose a folder under Robot, Field, KoP, or Offseason and enter a valid Windows folder name.");

        var gate = FolderWrites.GetOrAdd(repo, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var folders = await indexer.Folders(repo, ct);
            var parent = folders.FirstOrDefault(p => p.Equals(request.Parent, StringComparison.OrdinalIgnoreCase)) ?? request.Parent;
            var children = await gitea.ListDirectory(repo, parent, ct)
                ?? throw new PortalProblem(404, "The parent folder was not found. Refresh the vault and try again.");
            var existing = children.FirstOrDefault(c => c.Name.Equals(request.Name, StringComparison.OrdinalIgnoreCase));
            if (existing.Name != null)
            {
                if (existing.Type == "dir" && existing.Name == request.Name)
                {
                    var existingPath = $"{parent}/{existing.Name}";
                    if (!folders.Contains(existingPath, StringComparer.OrdinalIgnoreCase))
                        await IndexFolderChange(repo, ct);
                    return new CreatedFolder(existingPath);
                }
                throw new PortalProblem(409, "That name is already in use in this folder.");
            }
            var path = $"{parent}/{request.Name}";
            await gitea.CommitFiles(repo, $"Create {path}", string.IsNullOrWhiteSpace(fullName) ? user : fullName,
                $"{user}@{_o.UserEmailDomain}", [($"{path}/README.txt", FolderMarker(request.Name), null)], ct);
            await IndexFolderChange(repo, ct);
            return new CreatedFolder(path);
        }
        finally { gate.Release(); }
    }

    public async Task<CreatedFolder> DeleteEmptyFolder(string user, string fullName, DeleteFolderRequest request, CancellationToken ct)
    {
        var repo = _o.CanonicalRepo(request.Repo);
        if (!_o.IsWatched(repo)) throw new PortalProblem(404, "That vault was not found.");
        if (!Frc6147.Pdm.Core.Vault.FolderRules.CanCreateIn(request.Path) || request.Path.Count(c => c == '/') < 2)
            throw new PortalProblem(400, "Choose a vault subfolder.");

        var gate = FolderWrites.GetOrAdd(repo, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var folders = await indexer.Folders(repo, ct);
            var path = folders.FirstOrDefault(p => p.Equals(request.Path, StringComparison.OrdinalIgnoreCase)) ?? request.Path;
            var markers = new List<(string Path, string Sha)>();
            var pending = new Queue<string>();
            pending.Enqueue(path);
            while (pending.TryDequeue(out var folder))
            {
                var entries = await gitea.ListDirectory(repo, folder, ct);
                if (entries == null)
                {
                    if (folder == path)
                    {
                        if (folders.Contains(path, StringComparer.OrdinalIgnoreCase)) await IndexFolderChange(repo, ct);
                        return new CreatedFolder(path);
                    }
                    throw new PortalProblem(409, "The folder changed. Refresh and try again.");
                }
                foreach (var entry in entries)
                {
                    var child = folder + "/" + entry.Name;
                    if (entry.Type == "dir") { pending.Enqueue(child); continue; }
                    if (entry.Type == "file" && entry.Name == "README.txt")
                    {
                        var marker = await gitea.ReadText(repo, child, ct);
                        if (marker.HasValue && marker.Value.Text == FolderMarker(VaultPaths.FileName(folder)))
                        {
                            markers.Add((child, marker.Value.Sha));
                            continue;
                        }
                    }
                    throw new PortalProblem(409, "Move or delete the files in this folder first.");
                }
            }
            if (!markers.Any(m => m.Path == path + "/README.txt"))
                throw new PortalProblem(409, "This folder is managed by the vault.");
            await gitea.DeleteFiles(repo, $"Delete {path}", string.IsNullOrWhiteSpace(fullName) ? user : fullName,
                $"{user}@{_o.UserEmailDomain}", markers, ct);
            await IndexFolderChange(repo, ct);
            return new CreatedFolder(path);
        }
        finally { gate.Release(); }
    }

    private static string FolderMarker(string name) => $"Vault folder for {name}.\n";

    private async Task IndexFolderChange(string repo, CancellationToken ct)
    {
        var result = await indexer.Run(repo, false, ct);
        if (result.Error != null) throw new PortalProblem(503, "The folder is saved. The portal is waiting to index the vault.");
    }

    // Checks in updated settings and folder markers as one change in the vault.
    public async Task<SettingsDto> SaveSettings(string admin, string adminName, string? repo, SettingsRequest req, CancellationToken ct)
    {
        repo = _o.CanonicalRepo(repo);
        var file = await gitea.ReadText(repo, VaultPaths.SettingsPath, ct)
            ?? throw new PortalProblem(404, "This vault has no settings file yet.");
        var root = JsonNode.Parse(file.Text)!.AsObject();
        var old = VaultSettings.Parse(JsonDocument.Parse(file.Text).RootElement);

        if (req.Season < 2000 || req.Season > 2099) throw new PortalProblem(400, "The season is a year like 2027.");
        var subs = new List<Subsystem>();
        foreach (var e in req.Subsystems ?? new())
        {
            var code = (e.Code ?? "").Trim().ToUpperInvariant();
            var name = (e.Name ?? "").Trim();
            if (!CodeRe().IsMatch(code)) throw new PortalProblem(400, $"Subsystem code \"{e.Code}\" must be 2 capital letters, like DT.");
            if (name.Length is 0 or > 40) throw new PortalProblem(400, $"Give subsystem {code} a name of up to 40 letters.");
            if (name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
                throw new PortalProblem(400, $"The name of {code} cannot have / \\ : * ? \" < > or |.");
            if (subs.Any(s => s.Code == code)) throw new PortalProblem(400, $"Code {code} is used twice.");
            var was = old.Subsystems.FirstOrDefault(s => s.Code == code);
            var folder = string.IsNullOrWhiteSpace(e.Folder) ? was?.Folder ?? DefaultFolder(req.Season, code, name) : e.Folder.Trim().Trim('/');
            if (req.Season != old.Season && (folder == old.Season.ToString() ||
                folder.StartsWith(old.Season + "/", StringComparison.Ordinal)))
                folder = req.Season + folder[old.Season.ToString().Length..];
            subs.Add(new Subsystem(code, name, folder));
        }
        if (subs.Count == 0) throw new PortalProblem(400, "Keep at least one subsystem.");

        foreach (var gone in old.Subsystems.Where(o => subs.All(s => s.Code != o.Code)))
        {
            var inUse = await db.Reservations.AnyAsync(r => r.Subsystem == gone.Code && r.Season == old.Season, ct)
                || await db.Files.AnyAsync(f => f.Repo == repo && !f.Deleted && f.Path.StartsWith(gone.Folder + "/"), ct);
            if (inUse)
                throw new PortalProblem(409, $"{gone.Code} {gone.Name} already has part numbers or files, so it cannot be removed.");
        }

        var oldProcesses = ProcessList(JsonDocument.Parse(file.Text).RootElement);
        var processes = oldProcesses;
        if (req.Processes != null)
        {
            processes = req.Processes.Select(p => (p ?? "").Trim()).Where(p => p.Length > 0).ToList();
            if (processes.Count == 0) throw new PortalProblem(400, "Keep at least one process.");
            if (processes.Any(p => p.Length > 40)) throw new PortalProblem(400, "Keep process names under 40 letters.");
            if (processes.GroupBy(p => p, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new PortalProblem(400, "A process is in the list twice.");
            if (root["lists"] is JsonObject lists) lists["Process"] = new JsonArray(processes.Select(p => (JsonNode)p).ToArray());
        }

        root["season"] = req.Season;
        var arr = new JsonArray();
        foreach (var s in subs) arr.Add(new JsonObject { ["code"] = s.Code, ["name"] = s.Name, ["folder"] = s.Folder });
        root["subsystems"] = arr;
        var text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n";

        var schemaText = await gitea.ReadText(repo, ".pdm/schema/settings.schema.json", ct);
        if (schemaText != null)
        {
            var schema = JsonSchema.FromText(schemaText.Value.Text, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
            var r = schema.Evaluate(JsonDocument.Parse(text).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!r.IsValid)
            {
                var first = r.Details?.Where(d => d.Errors is { Count: > 0 })
                    .Select(d => $"{d.InstanceLocation}: {d.Errors!.Values.First()}").FirstOrDefault();
                throw new PortalProblem(400, "The new settings do not pass the settings check" + (first == null ? "." : $" ({first})."));
            }
        }

        var folders = (await indexer.Folders(repo, ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes = new List<(string Path, string Text, string? Sha)>();
        if (!JsonNode.DeepEquals(JsonNode.Parse(file.Text), root))
            changes.Add((VaultPaths.SettingsPath, text, file.Sha));
        var newFolders = new (string, string)[]
        {
            ($"{req.Season}/Robot", $"Robot designs for {req.Season}."),
            ($"{req.Season}/Field", $"The {req.Season} game field from FIRST."),
            ($"{req.Season}/KoP", $"The {req.Season} Kit of Parts from FIRST."),
            ($"{req.Season}/Offseason", $"Offseason projects for {req.Season}."),
        }.Concat(subs.Select(s => (s.Folder, $"Parts and assemblies for the {s.Name} subsystem.")));
        foreach (var (folder, line) in newFolders)
        {
            if (folders.Contains(folder) || changes.Any(c => c.Path.Equals(folder + "/README.txt", StringComparison.OrdinalIgnoreCase))) continue;
            if (await gitea.ReadText(repo, folder + "/README.txt", ct) != null) continue;
            changes.Add((folder + "/README.txt", line + "\n", null));
        }

        if (changes.Count == 0) return await Settings(repo, ct);
        var what = changes.Any(c => c.Path == VaultPaths.SettingsPath)
            ? Describe(old, req.Season, subs, oldProcesses, processes) : $"Complete the {req.Season} vault layout";
        await gitea.CommitFiles(repo, what, string.IsNullOrWhiteSpace(adminName) ? admin : adminName,
            $"{admin}@{_o.UserEmailDomain}", changes, ct);
        // The check-in itself shows up in the activity feed when it is indexed.
        hub.Publish(new PortalEvent("settings", repo, admin, VaultPaths.SettingsPath, null, what));
        await indexer.Run(repo, false, ct);
        return await Settings(repo, ct);
    }

    private static List<string> ProcessList(JsonElement root) =>
        root.TryGetProperty("lists", out var l) && l.TryGetProperty("Process", out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];

    public static string Describe(VaultSettings old, int season, List<Subsystem> subs, List<string>? oldProcesses = null, List<string>? processes = null)
    {
        var parts = new List<string>();
        if (oldProcesses != null && processes != null && !oldProcesses.SequenceEqual(processes))
            parts.Add("processes " + string.Join(", ", processes));
        if (season != old.Season) parts.Add($"season {old.Season} to {season}");
        var added = subs.Where(s => old.Subsystems.All(o => o.Code != s.Code)).Select(s => $"{s.Code} {s.Name}").ToList();
        var removed = old.Subsystems.Where(o => subs.All(s => s.Code != o.Code)).Select(s => $"{s.Code} {s.Name}").ToList();
        var renamed = subs.Where(s => old.Subsystems.Any(o => o.Code == s.Code && o.Name != s.Name)).Select(s => $"{s.Code} {s.Name}").ToList();
        if (added.Count > 0) parts.Add("add " + string.Join(", ", added));
        if (removed.Count > 0) parts.Add("remove " + string.Join(", ", removed));
        if (renamed.Count > 0) parts.Add("rename " + string.Join(", ", renamed));
        return parts.Count == 0 ? "Change subsystem folders" : "Change settings: " + string.Join("; ", parts);
    }

    public async Task<StorageDto> Storage(CancellationToken ct)
    {
        var dir = string.IsNullOrEmpty(_o.DataDir) ? "/" : _o.DataDir;
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir)) ?? "/");
        long portalFiles = 0;
        var files = Path.Combine(dir, "files");
        if (Directory.Exists(files))
            portalFiles = new DirectoryInfo(files).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        var repo = _o.VaultRepo;
        var vaultKb = await gitea.RepoSizeKb(repo, ct);
        var oids = await db.Versions.Where(v => v.Repo == repo && v.LfsOid != null)
            .GroupBy(v => v.LfsOid).Select(g => g.Max(v => v.LfsSize ?? 0)).ToListAsync(ct);
        var cadFiles = await db.Files.CountAsync(f => f.Repo == repo && !f.Deleted, ct);
        return new StorageDto(drive.TotalSize, drive.AvailableFreeSpace, portalFiles, vaultKb * 1024, oids.Sum(), cadFiles, oids.Count);
    }

    public async Task<List<ClientDto>> Clients(CancellationToken ct) =>
        (await db.Clients.AsNoTracking().OrderByDescending(c => c.LastSeen).ToListAsync(ct))
            .Select(c => new ClientDto(c.User, c.Client, c.Version, c.LastSeen)).ToList();
}

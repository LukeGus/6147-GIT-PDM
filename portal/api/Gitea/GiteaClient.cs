using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Gitea;

public sealed record GiteaUser(long Id, string Login, string FullName, bool IsAdmin, bool Blocked = false);
public sealed record GiteaLock(string Id, string Path, string Owner, DateTimeOffset LockedAt);
public sealed record OAuthTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);
public sealed record GiteaAccount(string Login, string FullName, bool IsAdmin, bool Active, bool ProhibitLogin, bool Restricted,
    DateTimeOffset? LastLogin, DateTimeOffset? Created);

public sealed class GiteaException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

// Calls Gitea on its local address. Most calls use the portal service account token.
public sealed class GiteaClient(HttpClient http, IOptions<PortalOptions> options)
{
    private readonly PortalOptions _o = options.Value;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };
    private readonly Dictionary<string, long> _teamIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _teamGate = new(1, 1);

    private string Base => _o.GiteaLocalUrl.TrimEnd('/') + "/";

    private HttpRequestMessage Api(HttpMethod method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(method, Base + "api/v1" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("token", _o.ServiceToken);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body != null)
            req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        return req;
    }

    private HttpRequestMessage Lfs(HttpMethod method, string repo, string path, object? body = null)
    {
        var req = new HttpRequestMessage(method, $"{Base}{_o.Org}/{repo}.git/info/lfs/{path}");
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_o.ServiceUser}:{_o.ServiceToken}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.git-lfs+json"));
        if (body != null)
            req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/vnd.git-lfs+json");
        return req;
    }

    private static async Task<GiteaException> Fail(HttpResponseMessage res, string what, CancellationToken ct)
    {
        var text = await res.Content.ReadAsStringAsync(ct);
        if (text.Length > 300) text = text[..300];
        return new GiteaException($"Gitea {what} returned {(int)res.StatusCode}: {text}", res.StatusCode);
    }

    // Checks a user's own token (OAuth or personal) and returns who it belongs to, or null if it does not work.
    public async Task<GiteaUser?> GetUserForToken(string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Base + "api/v1/user");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return null;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /user", ct);
        var u = await res.Content.ReadFromJsonAsync<UserDto>(Json, ct);
        return u == null ? null : new GiteaUser(u.Id, u.Login, u.FullName ?? "", u.IsAdmin);
    }

    public async Task<GiteaUser?> GetUser(string login, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/users/{Uri.EscapeDataString(login)}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /users", ct);
        var u = await res.Content.ReadFromJsonAsync<UserDto>(Json, ct);
        return u == null ? null : new GiteaUser(u.Id, u.Login, u.FullName ?? "", u.IsAdmin, u.ProhibitLogin || u.Active == false);
    }

    private async Task<long?> TeamId(string team, CancellationToken ct)
    {
        await _teamGate.WaitAsync(ct);
        try
        {
            if (_teamIds.TryGetValue(team, out var id)) return id;
            using var res = await http.SendAsync(Api(HttpMethod.Get, $"/orgs/{_o.Org}/teams?limit=50"), ct);
            if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /orgs/teams", ct);
            var teams = await res.Content.ReadFromJsonAsync<List<TeamDto>>(Json, ct) ?? new();
            foreach (var t in teams) _teamIds[t.Name] = t.Id;
            return _teamIds.TryGetValue(team, out id) ? id : null;
        }
        finally { _teamGate.Release(); }
    }

    public async Task<bool> IsTeamMember(string team, string login, CancellationToken ct)
    {
        var id = await TeamId(team, ct);
        if (id == null) return false;
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/teams/{id}/members/{Uri.EscapeDataString(login)}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /teams/members", ct);
        return true;
    }

    public async Task<bool> RepoExists(string repo, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /repos", ct);
        return true;
    }

    public async Task<string?> TagCommit(string repo, string tag, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}/tags/{Uri.EscapeDataString(tag)}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /tags", ct);
        var value = await res.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return value.GetProperty("commit").GetProperty("sha").GetString()
            ?? throw new GiteaException("The release tag has no commit.");
    }

    public async Task<bool> TagExists(string repo, string tag, CancellationToken ct) =>
        await TagCommit(repo, tag, ct) != null;

    // A message makes it an annotated tag.
    public async Task CreateTag(string repo, string tag, string target, string message, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Post, $"/repos/{_o.Org}/{repo}/tags",
            new { tag_name = tag, target, message }), ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST /tags", ct);
    }

    public async Task<List<GiteaLock>> ListLocks(string repo, CancellationToken ct)
    {
        var all = new List<GiteaLock>();
        string? cursor = null;
        for (var page = 0; page < 1000; page++)
        {
            var path = "locks?limit=100" + (cursor == null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            using var res = await http.SendAsync(Lfs(HttpMethod.Get, repo, path), ct);
            if (!res.IsSuccessStatusCode) throw await Fail(res, "GET lfs/locks", ct);
            var body = await res.Content.ReadFromJsonAsync<LockList>(Json, ct);
            foreach (var l in body?.Locks ?? new())
                all.Add(new GiteaLock(l.Id, l.Path, l.Owner?.Name ?? "", l.LockedAt.ToUniversalTime()));
            cursor = body?.NextCursor;
            if (string.IsNullOrEmpty(cursor)) break;
        }
        return all;
    }

    public async Task<string> LockFile(string repo, string path, CancellationToken ct)
    {
        using var res = await http.SendAsync(Lfs(HttpMethod.Post, repo, "locks", new { path }), ct);
        if (res.StatusCode == HttpStatusCode.Conflict)
            throw new PortalProblem(409, "This file is checked out. Check it in before deleting it.");
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST lfs/locks", ct);
        return (await res.Content.ReadFromJsonAsync<LockResponse>(Json, ct))?.Lock?.Id
            ?? throw new GiteaException("Gitea returned no checkout ID.");
    }

    public async Task ForceUnlock(string repo, string lockId, CancellationToken ct)
    {
        using var res = await http.SendAsync(Lfs(HttpMethod.Post, repo, $"locks/{Uri.EscapeDataString(lockId)}/unlock",
            new { force = true }), ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST lfs/locks/unlock", ct);
    }

    // Swaps an OAuth code for tokens. The web app sends its secret, the add-in does this itself.
    public Task<OAuthTokens> ExchangeCode(string code, string verifier, string redirectUri, CancellationToken ct) =>
        TokenRequest(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = _o.OAuthClientId,
            ["client_secret"] = _o.OAuthClientSecret,
            ["code_verifier"] = verifier,
        }, "token exchange", ct);

    // New access token from a refresh token. Null when Gitea no longer accepts the refresh token.
    public async Task<OAuthTokens?> RefreshTokens(string refreshToken, CancellationToken ct)
    {
        try
        {
            return await TokenRequest(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = _o.OAuthClientId,
                ["client_secret"] = _o.OAuthClientSecret,
            }, "token refresh", ct);
        }
        catch (GiteaException e) when (e.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            return null;
        }
    }

    private async Task<OAuthTokens> TokenRequest(Dictionary<string, string> form, string what, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Base + "login/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(form),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, what, ct);
        var tok = await res.Content.ReadFromJsonAsync<TokenDto>(Json, ct);
        if (string.IsNullOrEmpty(tok?.AccessToken)) throw new GiteaException("Gitea gave no access token");
        var life = tok.ExpiresIn is > 0 ? tok.ExpiresIn.Value : 3600;
        return new OAuthTokens(tok.AccessToken, tok.RefreshToken, DateTimeOffset.UtcNow.AddSeconds(life));
    }

    // LFS request made with a person's own token, so Gitea sees that person.
    private HttpRequestMessage LfsAs(string token, string login, HttpMethod method, string repo, string path, object? body = null)
    {
        var req = Lfs(method, repo, path, body);
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{login}:{token}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        return req;
    }

    // Check out as the person. If they have it already, that check out comes back. A 409 means someone else has it.
    public async Task<GiteaLock> LockAs(string token, string login, string repo, string path, CancellationToken ct)
    {
        using var res = await http.SendAsync(LfsAs(token, login, HttpMethod.Post, repo, "locks", new { path }), ct);
        if (res.StatusCode == HttpStatusCode.Conflict)
        {
            var existing = await res.Content.ReadFromJsonAsync<LockResponse>(Json, ct);
            var who = existing?.Lock?.Owner?.Name;
            if (existing?.Lock != null && who != null && who.Equals(login, StringComparison.OrdinalIgnoreCase))
                return new GiteaLock(existing.Lock.Id, existing.Lock.Path, who, existing.Lock.LockedAt.ToUniversalTime());
            throw new PortalProblem(409, who == null ? "Someone else has this checked out." : $"{who} has this checked out.");
        }
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new PortalProblem(403, "Gitea did not let you check out this file. Sign in again, or ask an admin.");
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST lfs/locks", ct);
        var l = (await res.Content.ReadFromJsonAsync<LockResponse>(Json, ct))?.Lock
            ?? throw new GiteaException("Gitea returned no checkout ID.");
        return new GiteaLock(l.Id, l.Path, l.Owner?.Name ?? login, l.LockedAt.ToUniversalTime());
    }

    // Undo your own check out (not forced).
    public async Task UnlockAs(string token, string login, string repo, string lockId, CancellationToken ct)
    {
        using var res = await http.SendAsync(LfsAs(token, login, HttpMethod.Post, repo, $"locks/{Uri.EscapeDataString(lockId)}/unlock",
            new { force = false }), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return;
        if (res.StatusCode == HttpStatusCode.Forbidden)
            throw new PortalProblem(403, "That check out belongs to someone else.");
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST lfs/locks/unlock", ct);
    }

    // Sends one file to Git LFS as the person (batch API, basic transfer). Skips it when the server has it already.
    public async Task LfsUpload(string token, string login, string repo, string oid, long size, string file, CancellationToken ct)
    {
        var body = new
        {
            operation = "upload",
            transfers = new[] { "basic" },
            objects = new[] { new { oid, size } },
            hash_algo = "sha256",
        };
        using var res = await http.SendAsync(LfsAs(token, login, HttpMethod.Post, repo, "objects/batch", body), ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new PortalProblem(403, "Gitea did not let you upload files. Sign in again, or ask an admin.");
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST lfs/objects/batch", ct);
        var batch = await res.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var obj = batch.GetProperty("objects").EnumerateArray().FirstOrDefault();
        if (obj.ValueKind != JsonValueKind.Object) throw new GiteaException("Gitea LFS gave no answer for the file.");
        if (obj.TryGetProperty("error", out var err))
            throw new GiteaException("Gitea LFS refused the file: " + (err.TryGetProperty("message", out var m) ? m.GetString() : "unknown"));
        if (!obj.TryGetProperty("actions", out var actions) || !actions.TryGetProperty("upload", out var upload)) return;

        using (var put = new HttpRequestMessage(HttpMethod.Put, LocalHref(upload.GetProperty("href").GetString()!)))
        {
            await using var stream = File.OpenRead(file);
            put.Content = new StreamContent(stream);
            put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            put.Content.Headers.ContentLength = size;
            AddHeaders(put, upload);
            using var up = await http.SendAsync(put, ct);
            if (!up.IsSuccessStatusCode) throw await Fail(up, "LFS upload", ct);
        }
        if (actions.TryGetProperty("verify", out var verify))
        {
            using var v = new HttpRequestMessage(HttpMethod.Post, LocalHref(verify.GetProperty("href").GetString()!))
            {
                Content = new StringContent(JsonSerializer.Serialize(new { oid, size }), Encoding.UTF8, "application/vnd.git-lfs+json"),
            };
            v.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.git-lfs+json"));
            AddHeaders(v, verify);
            using var vr = await http.SendAsync(v, ct);
            if (!vr.IsSuccessStatusCode) throw await Fail(vr, "LFS verify", ct);
        }
    }

    private static void AddHeaders(HttpRequestMessage req, JsonElement action)
    {
        if (!action.TryGetProperty("header", out var h) || h.ValueKind != JsonValueKind.Object) return;
        foreach (var kv in h.EnumerateObject())
        {
            req.Headers.Remove(kv.Name);
            req.Headers.TryAddWithoutValidation(kv.Name, kv.Value.GetString());
        }
    }

    // Gitea writes its public address into LFS links. The portal talks to it on the local one.
    private string LocalHref(string href)
    {
        var pub = _o.GiteaPublicUrl.TrimEnd('/') + "/";
        return href.StartsWith(pub, StringComparison.OrdinalIgnoreCase) ? Base + href[pub.Length..] : href;
    }

    // Streams one file at a commit. LFS files come back as their real content, not the pointer.
    public async Task<HttpResponseMessage> Media(string repo, string path, string sha, CancellationToken ct)
    {
        var p = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}/media/{p}?ref={Uri.EscapeDataString(sha)}"),
            HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.IsSuccessStatusCode) return res;
        using (res) throw await Fail(res, "GET /media", ct);
    }

    public async Task<List<GiteaAccount>> AllUsers(CancellationToken ct)
    {
        var all = new List<GiteaAccount>();
        for (var page = 1; page < 100; page++)
        {
            using var res = await http.SendAsync(Api(HttpMethod.Get, $"/admin/users?limit=50&page={page}"), ct);
            if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /admin/users", ct);
            var list = await res.Content.ReadFromJsonAsync<List<AccountDto>>(Json, ct) ?? new();
            all.AddRange(list.Select(ToAccount));
            if (list.Count < 50) break;
        }
        return all;
    }

    public async Task<GiteaAccount?> Account(string login, CancellationToken ct) =>
        (await AllUsers(ct)).FirstOrDefault(u => u.Login.Equals(login, StringComparison.OrdinalIgnoreCase));

    public async Task<List<string>> TeamMembers(string team, CancellationToken ct)
    {
        var id = await TeamId(team, ct) ?? throw new GiteaException($"Team {team} was not found");
        var all = new List<string>();
        for (var page = 1; page < 100; page++)
        {
            using var res = await http.SendAsync(Api(HttpMethod.Get, $"/teams/{id}/members?limit=50&page={page}"), ct);
            if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /teams/members", ct);
            var list = await res.Content.ReadFromJsonAsync<List<AccountDto>>(Json, ct) ?? new();
            all.AddRange(list.Select(u => u.Login));
            if (list.Count < 50) break;
        }
        return all;
    }

    public async Task SetTeamMember(string team, string login, bool member, CancellationToken ct)
    {
        var id = await TeamId(team, ct) ?? throw new GiteaException($"Team {team} was not found");
        using var res = await http.SendAsync(Api(member ? HttpMethod.Put : HttpMethod.Delete,
            $"/teams/{id}/members/{Uri.EscapeDataString(login)}"), ct);
        if (!res.IsSuccessStatusCode && !(res.StatusCode == HttpStatusCode.NotFound && !member))
            throw await Fail(res, "PUT /teams/members", ct);
    }

    // New local account. The person must pick their own password when they first sign in.
    public async Task CreateUser(string login, string fullName, string email, string password, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Post, "/admin/users", new
        {
            username = login, login_name = login, source_id = 0, full_name = fullName, email, password,
            must_change_password = true, send_notify = false, visibility = "private",
        }), ct);
        if (res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            throw new PortalProblem(409, text.Contains("already exists", StringComparison.OrdinalIgnoreCase)
                ? "That user name is taken. Pick another one." : "Gitea did not accept that user name. Use letters, digits and dashes.");
        }
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST /admin/users", ct);
    }

    // Gitea wants login_name and source_id on every edit of a local account.
    public async Task EditUser(string login, Dictionary<string, object> changes, CancellationToken ct)
    {
        changes["login_name"] = login;
        changes["source_id"] = 0;
        using var res = await http.SendAsync(Api(HttpMethod.Patch, $"/admin/users/{Uri.EscapeDataString(login)}", changes), ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, "PATCH /admin/users", ct);
    }

    public async Task<long> RepoSizeKb(string repo, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}"), ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /repos", ct);
        return (await res.Content.ReadFromJsonAsync<RepoDto>(Json, ct))?.Size ?? 0;
    }

    public async Task<List<(string Name, string Type)>?> ListDirectory(string repo, string path, CancellationToken ct)
    {
        var p = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}/contents/{p}?ref={Uri.EscapeDataString(_o.Branch)}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /contents", ct);
        var value = await res.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(x => (x.GetProperty("name").GetString()!, x.GetProperty("type").GetString()!)).ToList()
            : null;
    }

    // Text file at the branch head, with its blob sha. Null if missing.
    public async Task<(string Sha, string Text)?> ReadText(string repo, string path, CancellationToken ct)
    {
        var p = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}/contents/{p}?ref={Uri.EscapeDataString(_o.Branch)}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /contents", ct);
        var c = await res.Content.ReadFromJsonAsync<ContentDto>(Json, ct) ?? throw new GiteaException("Gitea gave no content");
        return (c.Sha, Encoding.UTF8.GetString(Convert.FromBase64String(c.Content ?? "")));
    }

    // One commit on the branch that creates or updates text files. Sha is the old blob for updates (null to create).
    public Task<string> CommitFiles(string repo, string message, string authorName, string authorEmail,
        IEnumerable<(string Path, string Text, string? Sha)> files, CancellationToken ct) =>
        ChangeFiles(repo, message, authorName, authorEmail, files.Select(f => new
        {
            operation = f.Sha == null ? "create" : "update",
            path = f.Path,
            content = Convert.ToBase64String(Encoding.UTF8.GetBytes(f.Text)),
            sha = f.Sha,
        }), ct);

    public Task<string> DeleteFiles(string repo, string message, string authorName, string authorEmail,
        IEnumerable<(string Path, string Sha)> files, CancellationToken ct) =>
        ChangeFiles(repo, message, authorName, authorEmail,
            files.Select(f => new { operation = "delete", path = f.Path, sha = f.Sha }), ct);

    private async Task<string> ChangeFiles<T>(string repo, string message, string authorName, string authorEmail,
        IEnumerable<T> files, CancellationToken ct)
    {
        var body = new
        {
            branch = _o.Branch,
            message,
            author = new { name = authorName, email = authorEmail },
            files = files.ToList(),
        };
        using var res = await http.SendAsync(Api(HttpMethod.Post, $"/repos/{_o.Org}/{repo}/contents", body), ct);
        if (res.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
            throw new PortalProblem(409, "The vault changed at the same time. Refresh and try again.");
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST /contents", ct);
        var r = await res.Content.ReadFromJsonAsync<ChangeResult>(Json, ct);
        return r?.Commit?.Sha ?? "";
    }

    private static GiteaAccount ToAccount(AccountDto u) =>
        new(u.Login, u.FullName ?? "", u.IsAdmin, u.Active, u.ProhibitLogin, u.Restricted, u.LastLogin, u.Created);

    private sealed record AccountDto(long Id, string Login, string? FullName, bool IsAdmin, bool Active, bool ProhibitLogin,
        bool Restricted, DateTimeOffset? LastLogin, DateTimeOffset? Created);
    private sealed record RepoDto(long Size);
    private sealed record ContentDto(string Sha, string? Content);
    private sealed record CommitRef(string? Sha);
    private sealed record ChangeResult(CommitRef? Commit);
    private sealed record UserDto(long Id, string Login, string? FullName, bool IsAdmin, bool ProhibitLogin = false, bool? Active = null);
    private sealed record TeamDto(long Id, string Name);
    private sealed record LockOwner(string Name);
    private sealed record LockDto(string Id, string Path, DateTimeOffset LockedAt, LockOwner? Owner);
    private sealed record LockList(List<LockDto>? Locks, string? NextCursor);
    private sealed record LockResponse(LockDto? Lock);
    private sealed record TokenDto(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int? ExpiresIn);
}

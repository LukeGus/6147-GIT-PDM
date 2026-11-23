using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Pdm.Portal.Gitea;

public sealed record GiteaUser(long Id, string Login, string FullName, bool IsAdmin);
public sealed record GiteaLock(string Id, string Path, string Owner, DateTimeOffset LockedAt);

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
        return u == null ? null : new GiteaUser(u.Id, u.Login, u.FullName ?? "", u.IsAdmin);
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

    public async Task<bool> TagExists(string repo, string tag, CancellationToken ct)
    {
        using var res = await http.SendAsync(Api(HttpMethod.Get, $"/repos/{_o.Org}/{repo}/tags/{Uri.EscapeDataString(tag)}"), ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        if (!res.IsSuccessStatusCode) throw await Fail(res, "GET /tags", ct);
        return true;
    }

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

    public async Task ForceUnlock(string repo, string lockId, CancellationToken ct)
    {
        using var res = await http.SendAsync(Lfs(HttpMethod.Post, repo, $"locks/{Uri.EscapeDataString(lockId)}/unlock",
            new { force = true }), ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, "POST lfs/locks/unlock", ct);
    }

    // Swaps an OAuth code for an access token. The web app sends its secret, the add-in does this itself.
    public async Task<string> ExchangeCode(string code, string verifier, string redirectUri, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Base + "login/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["client_id"] = _o.OAuthClientId,
                ["client_secret"] = _o.OAuthClientSecret,
                ["code_verifier"] = verifier,
            }),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw await Fail(res, "token exchange", ct);
        var tok = await res.Content.ReadFromJsonAsync<TokenDto>(Json, ct);
        return tok?.AccessToken ?? throw new GiteaException("Gitea gave no access token");
    }

    private sealed record UserDto(long Id, string Login, string? FullName, bool IsAdmin);
    private sealed record TeamDto(long Id, string Name);
    private sealed record LockOwner(string Name);
    private sealed record LockDto(string Id, string Path, DateTimeOffset LockedAt, LockOwner? Owner);
    private sealed record LockList(List<LockDto>? Locks, string? NextCursor);
    private sealed record TokenDto([property: JsonPropertyName("access_token")] string? AccessToken);
}

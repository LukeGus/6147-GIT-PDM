using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Pdm.Portal.Gitea;

namespace Pdm.Portal.Auth;

public static class PdmAuth
{
    public const string Scheme = "Pdm";
    public const string Bearer = "GiteaBearer";
    public const string Cookie = "Cookies";
    public const string TeamPolicy = "Team";
    public const string AdminPolicy = "Admin";
    public const string CsrfHeader = "X-Pdm-Csrf";
    public const string FullNameClaim = "full_name";

    public static string User(this ClaimsPrincipal p) => p.Identity?.Name ?? throw new InvalidOperationException("No user");
}

public sealed record Access(bool Team, bool Admin);

// Who is in Team and Admins, read from Gitea with the service token. Cached for 5 minutes.
public sealed class Membership(IServiceScopeFactory scopes, IMemoryCache cache, IOptions<PortalOptions> options)
{
    public async Task<Access> Get(string login, CancellationToken ct)
    {
        var key = "access:" + login.ToLowerInvariant();
        if (cache.TryGetValue(key, out Access? a) && a != null) return a;
        await using var scope = scopes.CreateAsyncScope();
        var gitea = scope.ServiceProvider.GetRequiredService<GiteaClient>();
        if ((await gitea.GetUser(login, ct))?.Blocked != false)
        {
            a = new Access(false, false);
            cache.Set(key, a, TimeSpan.FromMinutes(5));
            return a;
        }
        var admin = await gitea.IsTeamMember(options.Value.AdminsTeamName, login, ct);
        var team = admin || await gitea.IsTeamMember(options.Value.TeamName, login, ct);
        a = new Access(team, admin);
        cache.Set(key, a, TimeSpan.FromMinutes(5));
        return a;
    }

    public async Task<IReadOnlyDictionary<string, string>> DisplayNames(CancellationToken ct)
    {
        const string key = "all-display-names";
        if (cache.TryGetValue(key, out IReadOnlyDictionary<string, string>? names) && names != null) return names;
        await using var scope = scopes.CreateAsyncScope();
        var gitea = scope.ServiceProvider.GetRequiredService<GiteaClient>();
        try
        {
            names = (await gitea.AllUsers(ct)).Where(u => !string.IsNullOrWhiteSpace(u.FullName))
                .ToDictionary(u => u.Login, u => u.FullName.Trim(), StringComparer.OrdinalIgnoreCase);
            cache.Set(key, names, TimeSpan.FromMinutes(5));
            return names;
        }
        catch (Exception ex) when (ex is GiteaException or HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new Dictionary<string, string>();
        }
    }

    public void Forget(string login)
    {
        cache.Remove("access:" + login.ToLowerInvariant());
        cache.Remove("all-display-names");
    }
}

// Accepts a Gitea token (from the add-in's OAuth sign in) as "Authorization: Bearer ...".
public sealed class GiteaBearerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory logger, UrlEncoder encoder,
    IServiceScopeFactory scopes, IMemoryCache cache)
    : AuthenticationHandler<AuthenticationSchemeOptions>(o, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        string? token = null;
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = header[7..].Trim();
        else if (header.StartsWith("token ", StringComparison.OrdinalIgnoreCase)) token = header[6..].Trim();
        if (string.IsNullOrEmpty(token)) return AuthenticateResult.NoResult();

        var key = "token:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        if (!cache.TryGetValue(key, out GiteaUser? user))
        {
            await using var scope = scopes.CreateAsyncScope();
            user = await scope.ServiceProvider.GetRequiredService<GiteaClient>().GetUserForToken(token, Context.RequestAborted);
            cache.Set(key, user, TimeSpan.FromMinutes(user == null ? 1 : 5));
        }
        if (user == null) return AuthenticateResult.Fail("The sign in is not valid any more. Sign in again.");
        var id = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, user.Login),
            new Claim(PdmAuth.FullNameClaim, user.FullName),
        }, Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(id), Scheme.Name));
    }
}

public sealed class AccessRequirement(bool admin) : IAuthorizationRequirement
{
    public bool Admin { get; } = admin;
}

public sealed class AccessHandler(Membership membership) : AuthorizationHandler<AccessRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AccessRequirement req)
    {
        var login = context.User.Identity?.Name;
        if (string.IsNullOrEmpty(login) || context.User.Identity?.IsAuthenticated != true) return;
        var a = await membership.Get(login, CancellationToken.None);
        if (req.Admin ? a.Admin : a.Team) context.Succeed(req);
    }
}

// Plain JSON answers instead of redirects when sign in or rights are missing.
public sealed class PlainAuthResults : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext ctx, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Challenged)
        {
            await Problem(ctx, 401, "Sign in first.");
            return;
        }
        if (result.Forbidden)
        {
            var admin = policy.Requirements.OfType<AccessRequirement>().Any(r => r.Admin);
            await Problem(ctx, 403, admin
                ? "Only admins can do this."
                : "Your account is not on the 6147 team in Gitea. Ask an admin to add you.");
            return;
        }
        await _default.HandleAsync(next, ctx, policy, result);
    }

    public static Task Problem(HttpContext ctx, int status, string detail) =>
        Results.Problem(detail: detail, statusCode: status).ExecuteAsync(ctx);
}

// Cookie sign in needs this header on changes, so other sites cannot post as the user.
public sealed class CsrfMiddleware(RequestDelegate next)
{
    public async Task Invoke(HttpContext ctx)
    {
        var m = ctx.Request.Method;
        var safe = HttpMethods.IsGet(m) || HttpMethods.IsHead(m) || HttpMethods.IsOptions(m);
        var usesCookie = ctx.Request.Headers.Authorization.Count == 0 && ctx.Request.Cookies.ContainsKey("pdm_session");
        if (!safe && usesCookie && !ctx.Request.Path.StartsWithSegments("/api/hooks") && !ctx.Request.Headers.ContainsKey(PdmAuth.CsrfHeader))
        {
            await PlainAuthResults.Problem(ctx, 403, $"Missing the {PdmAuth.CsrfHeader} header.");
            return;
        }
        await next(ctx);
    }
}

public static class Pkce
{
    public static string Verifier() => Base64Url(RandomNumberGenerator.GetBytes(32));
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    public static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

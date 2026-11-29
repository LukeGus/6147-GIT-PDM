using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Pdm.Portal.Auth;
using Pdm.Portal.Data;
using Pdm.Portal.Gitea;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Web;

// The signed in person's own Gitea token, so check outs and check ins are made as them.
// The add-in (and the tests) send it as Bearer. The web app signs in once and the portal keeps it encrypted.
public sealed class UserGitea(PortalDb db, GiteaClient gitea, IDataProtectionProvider dp, IHttpContextAccessor http)
{
    public const string SignInAgain = "Sign in again so the portal can check out and check in for you.";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private IDataProtector Protector => dp.CreateProtector("pdm-user-token");

    public sealed record Who(string Login, string FullName, string Token);

    public async Task<Who> Get(ClaimsPrincipal user, CancellationToken ct)
    {
        var login = user.User();
        var name = user.FindFirstValue(PdmAuth.FullNameClaim);
        var full = string.IsNullOrWhiteSpace(name) ? login : name;
        var header = http.HttpContext?.Request.Headers.Authorization.ToString() ?? "";
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return new Who(login, full, header[7..].Trim());
        if (header.StartsWith("token ", StringComparison.OrdinalIgnoreCase)) return new Who(login, full, header[6..].Trim());
        return new Who(login, full, await Stored(login, ct));
    }

    public async Task Save(string login, OAuthTokens t, CancellationToken ct)
    {
        var row = await db.UserTokens.FindAsync([login], ct);
        if (row == null) db.UserTokens.Add(row = new UserToken { Login = login });
        row.AccessToken = Protector.Protect(t.AccessToken);
        row.RefreshToken = t.RefreshToken == null ? null : Protector.Protect(t.RefreshToken);
        row.ExpiresAt = t.ExpiresAt;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task Forget(string login, CancellationToken ct)
    {
        var row = await db.UserTokens.FindAsync([login], ct);
        if (row == null) return;
        db.UserTokens.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    private async Task<string> Stored(string login, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd(login, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var row = await db.UserTokens.FindAsync([login], ct) ?? throw new PortalProblem(401, SignInAgain);
            await db.Entry(row).ReloadAsync(ct);
            try
            {
                if (row.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return Protector.Unprotect(row.AccessToken);
                if (row.RefreshToken == null) throw new PortalProblem(401, SignInAgain);
                var fresh = await gitea.RefreshTokens(Protector.Unprotect(row.RefreshToken), ct);
                if (fresh == null)
                {
                    db.UserTokens.Remove(row);
                    await db.SaveChangesAsync(ct);
                    throw new PortalProblem(401, SignInAgain);
                }
                // Gitea may hand out a new refresh token each time. Keep the old one if it does not.
                await Save(login, fresh with { RefreshToken = fresh.RefreshToken ?? Protector.Unprotect(row.RefreshToken) }, ct);
                return fresh.AccessToken;
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                throw new PortalProblem(401, SignInAgain);
            }
        }
        finally { gate.Release(); }
    }
}

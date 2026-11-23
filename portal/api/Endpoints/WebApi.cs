using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Pdm.Portal.Admin;
using Pdm.Portal.Auth;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;
using Pdm.Portal.Queries;

namespace Pdm.Portal.Endpoints;

public sealed record MadeRequest(bool Made);
public sealed record RepoDto(string Name, bool Vault, int Files, DateTimeOffset? LastRunAt, string? LastError);

// Endpoints the web app (G6) needs on top of the G5 API.
public static class WebApi
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/tree", (string? repo, string? path, QueryService qs, Indexer indexer, CancellationToken ct) =>
            qs.Tree(repo, path, indexer, ct)).WithTags("Files").WithSummary("Folders and files in one vault folder");

        api.MapGet("/releases", (string? repo, int? limit, QueryService qs, CancellationToken ct) =>
            qs.RecentReleases(repo, limit ?? 20, ct)).WithTags("Workflow").WithSummary("Newest releases first");

        api.MapGet("/shop", (string? repo, QueryService qs, CancellationToken ct) => qs.Shop(repo, ct))
            .WithTags("Shop").WithSummary("Released parts grouped by process, with shop files and made marks");

        api.MapPut("/shop/{releaseId:long}/made", async (long releaseId, MadeRequest req, ClaimsPrincipal user, PortalDb db,
            EventHub hub, CancellationToken ct) =>
        {
            var rel = await db.Releases.AsNoTracking().FirstOrDefaultAsync(r => r.Id == releaseId, ct)
                ?? throw new PortalProblem(404, "That release was not found.");
            var me = user.User();
            var row = await db.ShopMarks.FindAsync([releaseId], ct);
            if (row == null) db.ShopMarks.Add(row = new ShopMark { ReleaseId = releaseId });
            var changed = row.Made != req.Made || row.By == "";
            row.Made = req.Made; row.By = me; row.At = DateTimeOffset.UtcNow;
            if (changed)
                ActivityLog.Add(db, "shop", me, rel.Repo,
                    req.Made ? $"{me} marked {rel.Number} rev {rel.Revision} as made" : $"{me} marked {rel.Number} rev {rel.Revision} as not made",
                    rel.FileId, rel.Number, rel.Path);
            await db.SaveChangesAsync(ct);
            hub.Publish(new PortalEvent("shop", rel.Repo, me, rel.Path, rel.Number, req.Made ? "made" : "not made",
                new { releaseId, made = req.Made }));
            return new { releaseId, made = row.Made, by = row.By, at = row.At };
        }).WithTags("Shop");

        api.MapGet("/files/{id:long}/versions/{versionId:long}/download", async (long id, long versionId, PortalDb db,
            GiteaClient gitea, CancellationToken ct) =>
        {
            var v = await db.Versions.AsNoTracking().Include(x => x.Commit).Include(x => x.File)
                .FirstOrDefaultAsync(x => x.Id == versionId && x.FileId == id, ct)
                ?? throw new PortalProblem(404, "That version was not found.");
            if (v.Change == "D") throw new PortalProblem(404, "That version is a delete, there is nothing to download.");
            var res = await gitea.Media(v.Repo, v.Path, v.Commit.Sha, ct);
            var name = DownloadName(VaultPaths.FileName(v.Path), v.Id == v.File.LatestVersionId ? null : v.Commit.Sha);
            var type = res.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            return Results.Stream(async body =>
            {
                using (res) await res.Content.CopyToAsync(body, ct);
            }, type, name);
        }).WithTags("Files").WithSummary("Download any version of a file");

        api.MapGet("/repos", async (PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var states = await db.IndexStates.AsNoTracking().ToListAsync(ct);
            var counts = await db.Files.Where(f => !f.Deleted).GroupBy(f => f.Repo).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
            return o.Value.Repos.Select(r =>
            {
                var s = states.FirstOrDefault(x => x.Repo == r);
                return new RepoDto(r, r == o.Value.VaultRepo, counts.FirstOrDefault(c => c.Key == r)?.N ?? 0, s?.LastRunAt, s?.LastError);
            }).ToList();
        }).RequireAuthorization(PdmAuth.AdminPolicy).WithTags("Admin");

        var admin = api.MapGroup("/admin").RequireAuthorization(PdmAuth.AdminPolicy).WithTags("Admin");
        admin.MapGet("/users", (AdminService a, CancellationToken ct) => a.Users(ct));
        admin.MapPost("/users", (NewUserRequest req, ClaimsPrincipal user, AdminService a, CancellationToken ct) =>
            a.AddUser(user.User(), req, ct)).WithSummary("Add a person. Answers with a temporary password, shown once");
        admin.MapPost("/users/{login}/disable", async (string login, ClaimsPrincipal user, AdminService a, CancellationToken ct) =>
        {
            await a.SetDisabled(user.User(), login, true, ct);
            return Results.NoContent();
        });
        admin.MapPost("/users/{login}/enable", async (string login, ClaimsPrincipal user, AdminService a, CancellationToken ct) =>
        {
            await a.SetDisabled(user.User(), login, false, ct);
            return Results.NoContent();
        });
        admin.MapPost("/users/{login}/reset-password", (string login, ClaimsPrincipal user, AdminService a, CancellationToken ct) =>
            a.ResetPassword(user.User(), login, ct)).WithSummary("New temporary password, shown once");
        admin.MapGet("/settings", (string? repo, AdminService a, CancellationToken ct) => a.Settings(repo, ct));
        admin.MapPut("/settings", (string? repo, SettingsRequest req, ClaimsPrincipal user, AdminService a, CancellationToken ct) =>
            a.SaveSettings(user.User(), user.FindFirstValue(PdmAuth.FullNameClaim) ?? "", repo, req, ct))
            .WithSummary("Change the season and subsystems (a check-in to .pdm/settings.json)");
        admin.MapGet("/storage", (AdminService a, CancellationToken ct) => a.Storage(ct));
        admin.MapGet("/clients", (AdminService a, CancellationToken ct) => a.Clients(ct)).WithSummary("Add-in versions in use");
    }

    // Old versions get the short commit in the name, so they are not mixed up with the current file.
    public static string DownloadName(string fileName, string? sha)
    {
        if (sha == null) return fileName;
        var ext = Path.GetExtension(fileName);
        return $"{Path.GetFileNameWithoutExtension(fileName)} ({sha[..7]}){ext}";
    }
}

// Remembers which add-in version each person runs, from "X-Pdm-Client: addin/1.2.3". Written at most every 10 minutes.
public sealed partial class ClientSeenMiddleware(RequestDelegate next)
{
    public const string Header = "X-Pdm-Client";

    [GeneratedRegex(@"^(?<client>[a-z][a-z0-9-]{0,30})/(?<version>[0-9A-Za-z.+-]{1,40})$")]
    private static partial Regex ClientRe();

    public static (string Client, string Version)? Parse(string? value)
    {
        var m = ClientRe().Match(value?.Trim() ?? "");
        return m.Success ? (m.Groups["client"].Value, m.Groups["version"].Value) : null;
    }

    public async Task Invoke(HttpContext ctx, IMemoryCache cache)
    {
        await next(ctx);
        var login = ctx.User.Identity?.IsAuthenticated == true ? ctx.User.Identity.Name : null;
        if (login == null || ctx.Response.StatusCode >= 400 || Parse(ctx.Request.Headers[Header]) is not { } c) return;
        var key = $"client:{login}:{c.Client}:{c.Version}";
        if (cache.TryGetValue(key, out _)) return;
        cache.Set(key, true, TimeSpan.FromMinutes(10));
        try
        {
            var db = ctx.RequestServices.GetRequiredService<PortalDb>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO clients_seen (\"user\", client, version, last_seen) VALUES ({login}, {c.Client}, {c.Version}, now()) ON CONFLICT (\"user\", client) DO UPDATE SET version = excluded.version, last_seen = now()");
        }
        catch (Exception ex)
        {
            ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Portal").LogWarning(ex, "Could not save the client version");
        }
    }
}

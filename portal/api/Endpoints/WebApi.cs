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
using Pdm.Portal.Workflow;

namespace Pdm.Portal.Endpoints;

public sealed record MadeRequest(bool Made);
public sealed record RepoDto(string Name, bool Vault, int Files, DateTimeOffset? LastRunAt, string? LastError);

// Endpoints the web app (G6) needs on top of the G5 API.
public static class WebApi
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/materials", (string? repo, AdminService service, CancellationToken ct) => service.Materials(repo, ct));
        api.MapGet("/tree", (string? repo, string? path, QueryService qs, Indexer indexer, CancellationToken ct) =>
            qs.Tree(repo, path, indexer, ct)).WithTags("Files").WithSummary("Folders and files in one vault folder");
        api.MapGet("/tree/overview", (string? repo, QueryService qs, Indexer indexer, CancellationToken ct) =>
            qs.Overview(repo, indexer, ct)).WithTags("Files").WithSummary("Every vault folder with totals, and the season's subsystems");
        api.MapGet("/library", async (string? repo, HttpContext http, QueryService qs, CancellationToken ct) =>
        {
            var items = await qs.Library(repo, ct);
            var body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(items, http.RequestServices
                .GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
            var tag = "W/\"" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body))[..16] + "\"";
            http.Response.Headers.ETag = tag;
            http.Response.Headers.CacheControl = "private, no-cache";
            if (http.Request.Headers.IfNoneMatch.Contains(tag)) return Results.StatusCode(304);
            return Results.Bytes(body, "application/json");
        }).WithTags("Files").WithSummary("Every library, Field and KoP part with its category and vendor");
        api.MapGet("/library/categories", () => LibraryIndex.Categories).WithTags("Library").WithSummary("Folders a new library part can go in");

        api.MapPost("/folders/delete", (DeleteFolderRequest req, ClaimsPrincipal user, AdminService service, CancellationToken ct) =>
            service.DeleteEmptyFolder(user.User(), user.FindFirstValue(PdmAuth.FullNameClaim) ?? "", req, ct)).WithTags("Files");
        api.MapPost("/folders", (FolderRequest req, ClaimsPrincipal user, AdminService service, CancellationToken ct) =>
            service.CreateFolder(user.User(), user.FindFirstValue(PdmAuth.FullNameClaim) ?? "", req, ct)).WithTags("Files");

        api.MapGet("/releases", (string? repo, int? limit, QueryService qs, CancellationToken ct) =>
            qs.RecentReleases(repo, limit ?? 20, ct)).WithTags("Workflow").WithSummary("Newest releases first");

        api.MapGet("/done", (string? repo, bool? archived, QueryService qs, CancellationToken ct) => qs.Shop(repo, ct, archived == true))
            .WithTags("Shop").WithSummary("Released parts grouped by process, with shop files and made marks");

        api.MapPut("/done/{releaseId:long}/made", async (long releaseId, MadeRequest req, ClaimsPrincipal user, PortalDb db,
            QueryService qs, EventHub hub, CancellationToken ct) =>
        {
            var rel = await db.Releases.AsNoTracking().FirstOrDefaultAsync(r => r.Id == releaseId, ct)
                ?? throw new PortalProblem(404, "That release was not found.");
            var allowed = (await qs.Shop(rel.Repo, ct)).Any(g => g.Items.Any(item => item.ReleaseId == releaseId));
            if (!allowed) throw new PortalProblem(409, "This job is not in the active Done list.");
            var me = user.User();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockShopRelease(db, releaseId, ct);
            var row = await db.ShopMarks.FindAsync([releaseId], ct);
            if (row?.ArchivedAt != null) throw new PortalProblem(409, "This job has been archived.");
            if (row == null) db.ShopMarks.Add(row = new ShopMark { ReleaseId = releaseId });
            var changed = row.Made != req.Made || row.By == "";
            row.Made = req.Made; row.By = me; row.At = DateTimeOffset.UtcNow;
            if (changed)
                ActivityLog.Add(db, "shop", me, rel.Repo,
                    req.Made ? $"{me} marked {rel.Number} rev {rel.Revision} as made" : $"{me} marked {rel.Number} rev {rel.Revision} as not made",
                    rel.FileId, rel.Number, rel.Path);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            hub.Publish(new PortalEvent("shop", rel.Repo, me, rel.Path, rel.Number, req.Made ? "made" : "not made",
                new { releaseId, made = req.Made }));
            return new { releaseId, made = row.Made, by = row.By, at = row.At };
        }).WithTags("Shop");

        api.MapPost("/done/archive", async (string? repo, ClaimsPrincipal user, QueryService qs, PortalDb db,
            EventHub hub, IOptions<PortalOptions> options, CancellationToken ct) =>
        {
            repo = options.Value.CanonicalRepo(repo);
            var items = (await qs.Shop(repo, ct)).SelectMany(g => g.Items).Where(item => item.Made).OrderBy(item => item.ReleaseId).ToList();
            var ids = items.Select(item => item.ReleaseId).ToList();
            var now = DateTimeOffset.UtcNow;
            var me = user.User();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            foreach (var id in ids) await LockShopRelease(db, id, ct);
            var count = await db.ShopMarks.Where(m => ids.Contains(m.ReleaseId) && m.Made && m.ArchivedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.ArchivedAt, now).SetProperty(m => m.ArchivedBy, me), ct);
            if (count > 0) ActivityLog.Add(db, "shop", me, repo, $"{me} archived {count} completed jobs");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            if (count > 0) hub.Publish(new PortalEvent("shop", repo, me, null, null, "archived"));
            return new { count };
        }).RequireAuthorization(PdmAuth.AdminPolicy).WithTags("Shop");

        api.MapPost("/done/{releaseId:long}/reopen", async (long releaseId, ClaimsPrincipal user, PortalDb db,
            EventHub hub, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockShopRelease(db, releaseId, ct);
            var rel = await db.Releases.Include(r => r.File).FirstOrDefaultAsync(r => r.Id == releaseId, ct)
                ?? throw new PortalProblem(404, "That release was not found.");
            var mark = await db.ShopMarks.FindAsync([releaseId], ct);
            if (rel.RevisedAt != null || rel.File is not { Deleted: false, State: FileState.Released })
                throw new PortalProblem(409, "Only the current release can be reopened.");
            if (mark?.ArchivedAt == null) return Results.NoContent();
            var me = user.User();
            ActivityLog.Add(db, "shop", me, rel.Repo, $"{me} reopened {rel.Number} rev {rel.Revision}, made by {mark.By} on {mark.At:u}",
                rel.FileId, rel.Number, rel.Path);
            mark.ArchivedAt = null;
            mark.ArchivedBy = null;
            mark.Made = false;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            hub.Publish(new PortalEvent("shop", rel.Repo, me, rel.Path, rel.Number, "reopened"));
            return Results.NoContent();
        }).RequireAuthorization(PdmAuth.AdminPolicy).WithTags("Shop");

        api.MapDelete("/files/{id:long}", async (long id, long versionId, bool? confirmReleased, ClaimsPrincipal user,
            WorkflowService workflow, CancellationToken ct) =>
        {
            await workflow.Delete(user.User(), id, versionId, confirmReleased == true, ct);
            return Results.NoContent();
        }).WithTags("Files").WithSummary("Delete a checked-in CAD file and keep its history");

        api.MapGet("/files/{id:long}/download", (long id, PortalDb db, GiteaClient gitea, CancellationToken ct) =>
            Download(id, null, db, gitea, ct)).WithTags("Files").WithSummary("Download the latest checked-in version");
        api.MapGet("/files/{id:long}/versions/{versionId:long}/download",
            (long id, long versionId, PortalDb db, GiteaClient gitea, CancellationToken ct) =>
                Download(id, versionId, db, gitea, ct)).WithTags("Files").WithSummary("Download any version of a file");

        MapAdmin(api);
    }

    private static async Task<IResult> Download(long id, long? versionId, PortalDb db, GiteaClient gitea, CancellationToken ct)
    {
        var v = await db.Versions.AsNoTracking().Include(x => x.Commit).Include(x => x.File)
            .FirstOrDefaultAsync(x => x.FileId == id &&
                (versionId != null ? x.Id == versionId : !x.File.Deleted && x.Id == x.File.LatestVersionId), ct)
            ?? throw new PortalProblem(404, "That version was not found.");
        if (v.Change == "D") throw new PortalProblem(404, "That version is a delete, there is nothing to download.");
        var res = await gitea.Media(v.Repo, v.Path, v.Commit.Sha, ct);
        var name = DownloadName(VaultPaths.FileName(v.Path), v.Id == v.File.LatestVersionId ? null : v.Commit.Sha);
        var type = res.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        return Results.Stream(async body =>
        {
            using (res) await res.Content.CopyToAsync(body, ct);
        }, type, name);
    }

    private static void MapAdmin(RouteGroupBuilder api)
    {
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
        admin.MapPut("/materials", (string? repo, MaterialsDto req, ClaimsPrincipal user, AdminService service, CancellationToken ct) =>
            service.SaveMaterials(user.User(), user.FindFirstValue(PdmAuth.FullNameClaim) ?? "", repo, req, ct));
        admin.MapGet("/settings", (string? repo, AdminService a, CancellationToken ct) => a.Settings(repo, ct));
        admin.MapPut("/settings", (string? repo, SettingsRequest req, ClaimsPrincipal user, AdminService a, CancellationToken ct) =>
            a.SaveSettings(user.User(), user.FindFirstValue(PdmAuth.FullNameClaim) ?? "", repo, req, ct))
            .WithSummary("Change the season and subsystems (a check-in to .pdm/settings.json)");
        admin.MapGet("/storage", (AdminService a, CancellationToken ct) => a.Storage(ct));
        admin.MapGet("/clients", (AdminService a, CancellationToken ct) => a.Clients(ct)).WithSummary("Add-in versions in use");
    }

    private static Task LockShopRelease(PortalDb db, long releaseId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({~releaseId})", ct);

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

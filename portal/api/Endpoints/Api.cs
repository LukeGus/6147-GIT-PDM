using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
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
using Pdm.Portal.Storage;
using Pdm.Portal.Workflow;

namespace Pdm.Portal.Endpoints;

public sealed record NumberRequest(string Subsystem, string Kind, string? Description, int? Season = null);
public sealed record NumberDto(string Number, string Subsystem, string Kind, string? Description, string ReservedBy,
    DateTimeOffset ReservedAt, DateTimeOffset? UsedAt, DateTimeOffset? ReleasedAt, DateTimeOffset ExpiresAt);
public sealed record ReleaseRequest(string? Commit, string Comment, string? ExpectedRevision = null, bool ExportPending = false);
public sealed record CompletePackageRequest(Dictionary<string, string> Files);
public sealed record ReviseRequest(string Reason);
public sealed record BreakRequest(string? Reason);
public sealed record PurgeRequest(string Path, string Commit);
public sealed record HookCheckRequest(string Repo, string Pusher, List<string>? Options, List<string>? Paths);
public sealed record MeDto(string Login, string FullName, bool Team, bool Admin, bool CanWork);
public sealed record AuthConfigDto(string GiteaUrl, string AuthorizeUrl, string TokenUrl, string AddinClientId,
    string AddinRedirect, string Scopes);
public sealed record SubsystemDto(string Code, string Name, string Folder);
public sealed record IndexStatusDto(string Repo, string? LastSha, int LastSeq, DateTimeOffset? LastRunAt, string? LastError);

public static class Api
{
    public const string AddinScopes = "read:user write:repository";

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(PdmAuth.TeamPolicy);
        var open = app.MapGroup("/api");

        open.MapGet("/health", async (PortalDb db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ok" }) : Results.Problem("Database is down", statusCode: 503))
            .AllowAnonymous().WithTags("System");

        MapAuth(open, api);
        MapHooks(open);
        open.MapGet("/addin", (IOptions<PortalOptions> o) => Results.Ok(new
        {
            minimumVersion = o.Value.AddinMinVersion,
            downloadUrl = o.Value.AddinDownloadUrl
        })).AllowAnonymous();

        api.MapGet("/subsystems", async (PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var s = await NumberService.LatestSettings(db, o.Value.VaultRepo, ct);
            return s?.Subsystems.Select(x => new SubsystemDto(x.Code, x.Name, x.Folder)).ToList() ?? new List<SubsystemDto>();
        }).WithTags("Numbers");

        api.MapGet("/season", async (PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var settings = await NumberService.LatestSettings(db, o.Value.VaultRepo, ct)
                ?? throw new PortalProblem(503, "The portal has not read the vault settings yet.");
            return Results.Ok(new { season = settings.Season });
        }).WithTags("Numbers");

        api.MapPost("/numbers", async (NumberRequest req, ClaimsPrincipal user, NumberService numbers, PortalDb db,
            IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var r = await numbers.Reserve(user.User(), req.Subsystem, req.Kind, req.Description, ct, req.Season);
            var days = (await NumberService.LatestSettings(db, o.Value.VaultRepo, ct))?.ReserveDays ?? 7;
            return Results.Ok(ToDto(r, days));
        }).WithTags("Numbers").WithSummary("Get the next part number for a subsystem");

        api.MapGet("/numbers/mine", async (ClaimsPrincipal user, PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var days = (await NumberService.LatestSettings(db, o.Value.VaultRepo, ct))?.ReserveDays ?? 7;
            var me = user.User();
            var list = await db.Reservations.AsNoTracking().Where(r => r.ReservedBy == me && r.ReleasedAt == null)
                .OrderByDescending(r => r.ReservedAt).Take(200).ToListAsync(ct);
            return list.Select(r => ToDto(r, days)).ToList();
        }).WithTags("Numbers");

        api.MapGet("/search", (string q, string? repo, int? limit, QueryService qs, CancellationToken ct) =>
            qs.Search(repo, q, limit ?? 50, ct)).WithTags("Files");

        api.MapGet("/files/by-path", async (string path, string? repo, PortalDb db, IOptions<PortalOptions> o, QueryService qs,
            CancellationToken ct) =>
        {
            var r = o.Value.CanonicalRepo(repo);
            var p = path.Replace('\\', '/').ToLowerInvariant();
            var id = await db.Files.Where(f => f.Repo == r && !f.Deleted && f.Path.ToLower() == p).Select(f => (long?)f.Id).FirstOrDefaultAsync(ct);
            return id == null ? Results.Problem(detail: "That file is not on the server yet.", statusCode: 404) : Results.Ok(await qs.File(id.Value, ct));
        }).WithTags("Files");

        api.MapGet("/files/{id:long}", (long id, QueryService qs, CancellationToken ct) => qs.File(id, ct)).WithTags("Files");
        api.MapGet("/files/{id:long}/history", (long id, QueryService qs, CancellationToken ct) => qs.History(id, ct)).WithTags("Files");
        api.MapGet("/files/{id:long}/bom", (long id, string? commit, QueryService qs, CancellationToken ct) => qs.Bom(id, commit, ct))
            .WithTags("Files").WithSummary("Indented BOM of an assembly, as of a commit (default newest)");
        api.MapGet("/files/{id:long}/where-used", (long id, string? commit, QueryService qs, CancellationToken ct) =>
            qs.WhereUsed(id, commit, ct)).WithTags("Files");
        api.MapGet("/files/{id:long}/releases", (long id, QueryService qs, CancellationToken ct) => qs.Releases(id, ct)).WithTags("Workflow");
        api.MapGet("/files/{id:long}/release-drawings", (long id, WorkflowService wf, CancellationToken ct) =>
            wf.ReleaseDrawings(id, ct)).WithTags("Workflow");

        api.MapPost("/files/{id:long}/release", async (long id, ReleaseRequest req, ClaimsPrincipal user, WorkflowService wf,
            CancellationToken ct) => QueryService.ToDto(await wf.Release(user.User(), id, req.Commit, req.Comment, ct, req.ExpectedRevision, req.ExportPending)))
            .WithTags("Workflow");
        api.MapPost("/files/{id:long}/revise", async (long id, ReviseRequest req, ClaimsPrincipal user, WorkflowService wf,
            CancellationToken ct) => QueryService.Summary(await wf.Revise(user.User(), id, req.Reason, ct)))
            .WithTags("Workflow");
        api.MapGet("/releases/{id:long}", async (long id, PortalDb db, CancellationToken ct) =>
        {
            var r = await db.Releases.AsNoTracking().Include(x => x.ShopFiles).FirstOrDefaultAsync(x => x.Id == id, ct);
            return r == null ? Results.Problem(detail: "That release was not found.", statusCode: 404) : Results.Ok(QueryService.ToDto(r));
        }).WithTags("Workflow");

        api.MapGet("/locks", (string? repo, QueryService qs, CancellationToken ct) => qs.Locks(repo, ct)).WithTags("Locks");
        api.MapPost("/locks/refresh", async (string? repo, LockService locks, IOptions<PortalOptions> o, QueryService qs,
            CancellationToken ct) =>
        {
            var r = o.Value.CanonicalRepo(repo);
            await locks.Refresh(r, ct);
            return await qs.Locks(r, ct);
        }).WithTags("Locks");
        api.MapPost("/locks/{id}/break", async (string id, string? repo, BreakRequest? req, ClaimsPrincipal user, LockService locks,
            IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var row = await locks.Break(o.Value.CanonicalRepo(repo), id, user.User(), req?.Reason, ct);
            return Results.Ok(new { broken = row.LockId, row.Path, row.Owner });
        }).RequireAuthorization(PdmAuth.AdminPolicy).WithTags("Locks");

        MapStorage(api);
        WebApi.Map(api);
        LibraryApi.Map(api);
        Pdm.Portal.Web.WorkApi.Map(api);

        api.MapGet("/activity", (string? repo, long? before, int? limit, string? user, string? type, QueryService qs, CancellationToken ct) =>
            qs.Activity(repo, before, limit ?? 50, ct, user, type)).WithTags("Activity");
        api.MapGet("/deleted", (string? repo, QueryService qs, CancellationToken ct) => qs.Deleted(repo, ct)).WithTags("Files");
        api.MapPost("/admin/deleted/purge", async (string? repo, PurgeRequest req, ClaimsPrincipal user,
            Indexer indexer, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            await indexer.PurgeDeletion(o.Value.CanonicalRepo(repo), req.Path, req.Commit, user.User(), ct);
            return Results.NoContent();
        }).RequireAuthorization(PdmAuth.AdminPolicy).WithTags("Admin");

        api.MapGet("/events", (EventHub hub, CancellationToken ct) => TypedResults.ServerSentEvents(Stream(hub, ct)))
            .WithTags("Events").WithSummary("Live events: lock, push, release, revise, number, ping");

        api.MapGet("/index/status", async (PortalDb db, CancellationToken ct) =>
            (await db.IndexStates.AsNoTracking().ToListAsync(ct))
                .Select(s => new IndexStatusDto(s.Repo, s.LastSha, s.LastSeq, s.LastRunAt, s.LastError)).ToList())
            .WithTags("System");
        api.MapPost("/index/run", async (string? repo, Indexer indexer, IOptions<PortalOptions> o, CancellationToken ct) =>
            await indexer.Run(o.Value.CanonicalRepo(repo), false, ct))
            .RequireAuthorization(PdmAuth.AdminPolicy).WithTags("System");
    }

    private static NumberDto ToDto(NumberReservation r, int days) => new(r.Number, r.Subsystem, r.Kind, r.Description, r.ReservedBy,
        r.ReservedAt, r.UsedAt, r.ReleasedAt, r.ReservedAt.AddDays(days));

    private static async IAsyncEnumerable<SseItem<PortalEvent>> Stream(EventHub hub, [EnumeratorCancellation] CancellationToken ct)
    {
        var ch = hub.Subscribe();
        try
        {
            yield return new SseItem<PortalEvent>(new PortalEvent("hello", "", null, null, null, "connected"), "hello");
            while (!ct.IsCancellationRequested)
            {
                bool? more = null;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(TimeSpan.FromSeconds(25));
                    try { more = await ch.Reader.WaitToReadAsync(wait.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }
                if (more == null)
                {
                    yield return new SseItem<PortalEvent>(new PortalEvent("ping", "", null, null, null, null), "ping");
                    continue;
                }
                if (more == false) yield break;
                while (ch.Reader.TryRead(out var e)) yield return new SseItem<PortalEvent>(e, e.Type);
            }
        }
        finally
        {
            hub.Unsubscribe(ch);
        }
    }

    private static void MapAuth(RouteGroupBuilder open, RouteGroupBuilder api)
    {
        open.MapGet("/auth/config", (IOptions<PortalOptions> o) =>
        {
            var g = o.Value.GiteaPublicUrl.TrimEnd('/') + "/";
            return new AuthConfigDto(g, g + "login/oauth/authorize", g + "login/oauth/access_token", o.Value.AddinClientId,
                o.Value.AddinRedirect, AddinScopes);
        }).AllowAnonymous().WithTags("Auth").WithSummary("What the add-in needs for its sign in (loopback redirect, PKCE)");

        open.MapGet("/auth/login", (string? returnUrl, HttpContext ctx, IDataProtectionProvider dp, IOptions<PortalOptions> o) =>
        {
            var state = Pkce.Verifier();
            var verifier = Pkce.Verifier();
            var back = IsLocal(returnUrl) ? returnUrl! : "/";
            var protector = dp.CreateProtector("pdm-oauth").ToTimeLimitedDataProtector();
            ctx.Response.Cookies.Append("pdm_oauth", protector.Protect($"{state}|{verifier}|{back}", TimeSpan.FromMinutes(10)),
                new CookieOptions { HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/api/auth", MaxAge = TimeSpan.FromMinutes(10) });
            var url = o.Value.GiteaPublicUrl.TrimEnd('/') + "/login/oauth/authorize" +
                $"?client_id={Uri.EscapeDataString(o.Value.OAuthClientId)}" +
                $"&redirect_uri={Uri.EscapeDataString(CallbackUrl(o.Value))}" +
                "&response_type=code" +
                $"&state={state}&code_challenge={Pkce.Challenge(verifier)}&code_challenge_method=S256" +
                $"&scope={Uri.EscapeDataString(AddinScopes)}";
            return Results.Redirect(url);
        }).AllowAnonymous().WithTags("Auth");

        open.MapGet("/auth/callback", async (string? code, string? state, string? error, HttpContext ctx, IDataProtectionProvider dp,
            GiteaClient gitea, Membership membership, Pdm.Portal.Web.UserGitea tokens, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            if (!string.IsNullOrEmpty(error)) return Results.Problem(detail: "Sign in was cancelled.", statusCode: 400);
            var cookie = ctx.Request.Cookies["pdm_oauth"];
            ctx.Response.Cookies.Delete("pdm_oauth", new CookieOptions { Path = "/api/auth" });
            string[] parts;
            try
            {
                parts = dp.CreateProtector("pdm-oauth").ToTimeLimitedDataProtector().Unprotect(cookie ?? "").Split('|', 3);
            }
            catch (CryptographicException)
            {
                return Results.Problem(detail: "Sign in took too long or was started somewhere else. Try again.", statusCode: 400);
            }
            if (parts.Length != 3 || string.IsNullOrEmpty(code) || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(parts[0]), Encoding.UTF8.GetBytes(state ?? "")))
                return Results.Problem(detail: "Sign in did not match. Try again.", statusCode: 400);

            var tokenSet = await gitea.ExchangeCode(code, parts[1], CallbackUrl(o.Value), ct);
            var user = await gitea.GetUserForToken(tokenSet.AccessToken, ct) ?? throw new GiteaException("Gitea did not accept its own token");
            var access = await membership.Get(user.Login, ct);
            if (!access.Team)
                return Results.Problem(detail: "Your account is not on the 6147 team in Gitea. Ask an admin to add you.", statusCode: 403);
            var id = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, user.Login),
                new Claim(PdmAuth.FullNameClaim, user.FullName),
            }, PdmAuth.Cookie);
            await tokens.Save(user.Login, tokenSet, ct);
            await ctx.SignInAsync(PdmAuth.Cookie, new ClaimsPrincipal(id));
            return Results.Redirect(parts[2]);
        }).AllowAnonymous().WithTags("Auth");

        api.MapPost("/auth/logout", async (HttpContext ctx, ClaimsPrincipal user, Pdm.Portal.Web.UserGitea tokens, CancellationToken ct) =>
        {
            if (ctx.Request.Headers.Authorization.Count == 0) await tokens.Forget(user.User(), ct);
            await ctx.SignOutAsync(PdmAuth.Cookie);
            return Results.NoContent();
        }).WithTags("Auth");

        api.MapGet("/me", async (ClaimsPrincipal user, HttpContext ctx, Membership membership, PortalDb db, CancellationToken ct) =>
        {
            var a = await membership.Get(user.User(), ct);
            // CanWork: the portal can check out and check in for you (it has your token).
            var me = user.User();
            var canWork = ctx.Request.Headers.Authorization.Count > 0 || await db.UserTokens.AnyAsync(t => t.Login == me, ct);
            return new MeDto(me, user.FindFirstValue(PdmAuth.FullNameClaim) ?? "", a.Team, a.Admin, canWork);
        }).WithTags("Auth");
    }

    private static string CallbackUrl(PortalOptions o) => o.PortalUrl.TrimEnd('/') + "/api/auth/callback";

    private static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\");

    private static void MapHooks(RouteGroupBuilder open)
    {
        open.MapPost("/hooks/gitea", async (HttpContext ctx, IndexQueue queue, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ct);
            var body = ms.ToArray();
            if (!ValidSignature(o.Value.WebhookSecret, body, ctx.Request.Headers["X-Gitea-Signature"].ToString()))
                return Results.Problem(detail: "Bad signature.", statusCode: 401);
            if (ctx.Request.Headers["X-Gitea-Event"].ToString() != "push") return Results.Accepted();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var repo = root.GetProperty("repository").GetProperty("name").GetString() ?? "";
            var gitRef = root.TryGetProperty("ref", out var r) ? r.GetString() : null;
            if (o.Value.IsWatched(repo) && gitRef == $"refs/heads/{o.Value.Branch}") queue.Enqueue(o.Value.CanonicalRepo(repo));
            return Results.Accepted();
        }).AllowAnonymous().WithTags("Hooks").WithSummary("Gitea push webhook (signed with the webhook secret)");

        open.MapGet("/hooks/check", async ([FromQuery] string repo, [FromQuery] string pusher, [FromQuery(Name = "option")] string[]? option,
            [FromQuery(Name = "path")] string[]? path, HttpContext ctx, WorkflowService wf, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            if (!ValidHookSecret(o.Value, ctx)) return Results.Problem(detail: "Bad hook secret.", statusCode: 401);
            return Results.Ok(await wf.HookCheck(repo, pusher, option ?? [], path ?? [], ct));
        }).AllowAnonymous().WithTags("Hooks").WithSummary("Release check for the pre-receive hook");

        open.MapPost("/hooks/check", async (HookCheckRequest req, HttpContext ctx, WorkflowService wf, IOptions<PortalOptions> o,
            CancellationToken ct) =>
        {
            if (!ValidHookSecret(o.Value, ctx)) return Results.Problem(detail: "Bad hook secret.", statusCode: 401);
            return Results.Ok(await wf.HookCheck(req.Repo, req.Pusher, req.Options ?? [], req.Paths ?? [], ct));
        }).AllowAnonymous().WithTags("Hooks").WithSummary("Same as GET, for long path lists");
    }

    public static bool ValidSignature(string secret, byte[] body, string signature)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signature)) return false;
        var mac = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(mac), Encoding.ASCII.GetBytes(signature.Trim().ToLowerInvariant()));
    }

    private static bool ValidHookSecret(PortalOptions o, HttpContext ctx)
    {
        var got = ctx.Request.Headers["X-Pdm-Hook-Secret"].ToString();
        return !string.IsNullOrEmpty(o.HookSecret) &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(got), Encoding.UTF8.GetBytes(o.HookSecret));
    }

    private static void MapStorage(RouteGroupBuilder api)
    {
        api.MapPut("/blobs/{oid}/{name}", async (string oid, string name, HttpContext ctx, ClaimsPrincipal user, PortalDb db,
            FileStore store, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            if (!FileStore.IsOid(oid) || !FileStore.PreviewTypes.ContainsKey(name))
                return Results.Problem(detail: "Previews are preview.png or preview.glb for a file's LFS oid.", statusCode: 400);
            if (!await db.Versions.AnyAsync(v => v.LfsOid == oid, ct))
                return Results.Problem(detail: "No checked in file has that content yet. Check in first, then upload previews.", statusCode: 404);
            if (ctx.Request.ContentLength > o.Value.MaxPreviewBytes)
                return Results.Problem(detail: $"The file is too big. The limit is {o.Value.MaxPreviewMb} MB.", statusCode: 413);
            var (size, sha) = await store.Save(store.PreviewPath(oid, name), ctx.Request.Body, o.Value.MaxPreviewBytes, ct);
            var row = await db.Blobs.FindAsync([oid, name], ct);
            if (row == null) db.Blobs.Add(row = new StoredBlob { Oid = oid, Name = name });
            row.Size = size; row.Sha256 = sha; row.UploadedBy = user.User(); row.UploadedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { oid, name, size, sha256 = sha });
        }).WithTags("Files").WithSummary("Upload a PNG or GLB preview for a file version (by LFS oid)");

        api.MapGet("/blobs/{oid}/{name}", (string oid, string name, FileStore store) =>
        {
            if (!FileStore.IsOid(oid) || !FileStore.PreviewTypes.TryGetValue(name, out var type)) return Results.NotFound();
            var p = store.PreviewPath(oid, name);
            return File.Exists(p) ? Results.File(p, type, enableRangeProcessing: true) : Results.NotFound();
        }).WithTags("Files");

        api.MapPost("/releases/{id:long}/done/complete", async (long id, CompletePackageRequest req,
            ClaimsPrincipal user, PortalDb db, FileStore store, EventHub hub, Membership membership, CancellationToken ct) =>
        {
            var release = await PackageRelease(id, user, db, membership, ct);
            if (req.Files is not { Count: > 0 } || req.Files.Any(x => !FileStore.IsShopName(x.Key) || !FileStore.IsOid(x.Value ?? "")))
                throw new PortalProblem(400, "Provide the names and hashes of the exported files.");
            var actual = await db.ShopFiles.Where(x => x.ReleaseId == id).ToDictionaryAsync(x => x.Name, x => x.Sha256, ct);
            if (req.Files.Any(x => !actual.TryGetValue(x.Key, out var hash) || hash != x.Value ||
                release.LfsOid == null || !File.Exists(store.ShopPath(release.LfsOid, x.Key))))
                throw new PortalProblem(409, "The package is still missing an export.");
            release.PackageStatus = "Ready";
            await db.SaveChangesAsync(ct);
            hub.Publish(new PortalEvent("package", release.Repo, user.User(), release.Path, release.Number, "Manufacturing files are ready."));
            return Results.NoContent();
        }).WithTags("Done");

        api.MapPost("/releases/{id:long}/done/failed", async (long id, ClaimsPrincipal user, PortalDb db, EventHub hub, Membership membership, CancellationToken ct) =>
        {
            var release = await PackageRelease(id, user, db, membership, ct);
            var updated = await db.Releases.Where(r => r.Id == id && r.PackageStatus == "Pending")
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.PackageStatus, "NeedsAttention"), ct);
            if (updated > 0)
                hub.Publish(new PortalEvent("package", release.Repo, user.User(), release.Path, release.Number, "Manufacturing files need attention."));
            return Results.NoContent();
        }).WithTags("Done");

        api.MapPut("/releases/{id:long}/done/{name}", async (long id, string name, HttpContext ctx, ClaimsPrincipal user, PortalDb db,
            FileStore store, IOptions<PortalOptions> o, Membership membership, CancellationToken ct) =>
        {
            if (!FileStore.IsShopName(name))
                return Results.Problem(detail: "Shop files must be PDF, DXF, DWG, STEP, STL, 3MF or ZIP with a plain name.", statusCode: 400);
            var rel = await db.Releases.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rel == null) return Results.Problem(detail: "That release was not found.", statusCode: 404);
            if (rel.PackageStatus != null && rel.ReleasedBy != user.User() && !(await membership.Get(user.User(), ct)).Admin)
                return Results.Forbid();
            if (rel.LfsOid == null) return Results.Problem(detail: "That release has no file content to attach to.", statusCode: 409);
            if (ctx.Request.ContentLength > o.Value.MaxShopFileBytes)
                return Results.Problem(detail: $"The file is too big. The limit is {o.Value.MaxShopFileMb} MB.", statusCode: 413);
            var target = store.ShopPath(rel.LfsOid, name);
            var (size, sha) = await store.Save(target, ctx.Request.Body, o.Value.MaxShopFileBytes, ct);
            if (Pdm.Portal.Web.UploadChecks.Export(name, await Pdm.Portal.Web.UploadChecks.Head(target, ct), size) is { } bad)
            {
                File.Delete(target);
                return Results.Problem(detail: bad, statusCode: 400);
            }
            var row = await db.ShopFiles.FirstOrDefaultAsync(s => s.ReleaseId == id && s.Name == name, ct);
            if (row == null) db.ShopFiles.Add(row = new ShopFile { ReleaseId = id, Name = name });
            row.Size = size; row.Sha256 = sha; row.UploadedBy = user.User(); row.UploadedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { release = id, name, size, sha256 = sha });
        }).WithTags("Workflow").WithSummary("Upload a shop file (PDF, DXF, STEP, STL) for a release");

        api.MapGet("/releases/{id:long}/done/{name}", async (long id, string name, PortalDb db, FileStore store, CancellationToken ct) =>
        {
            var rel = await db.Releases.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rel?.LfsOid == null || !FileStore.IsShopName(name)) return Results.NotFound();
            if (!await db.ShopFiles.AnyAsync(s => s.ReleaseId == id && s.Name == name, ct)) return Results.NotFound();
            var p = store.ShopPath(rel.LfsOid, name);
            return File.Exists(p)
                ? Results.File(p, FileStore.ShopTypes[Path.GetExtension(name)], fileDownloadName: name, enableRangeProcessing: true)
                : Results.NotFound();
        }).WithTags("Workflow");
    }

    private static async Task<Release> PackageRelease(long id, ClaimsPrincipal user, PortalDb db, Membership membership, CancellationToken ct)
    {
        var release = await db.Releases.FindAsync([id], ct) ?? throw new PortalProblem(404, "That release was not found.");
        if (release.ReleasedBy != user.User() && !(await membership.Get(user.User(), ct)).Admin)
            throw new PortalProblem(403, "Only the person who released this file or an admin can update its package.");
        return release;
    }
}

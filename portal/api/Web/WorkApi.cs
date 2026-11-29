using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Web;

public sealed record TemplateDto(long FileId, string Name, string Path, string Kind);

// Endpoints for working from the website without the add-in.
public static class WorkApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("").WithTags("Work");

        g.MapPost("/files/{id:long}/checkout", (long id, CheckOutRequest? req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.CheckOut(user, id, req?.Note, ct)).WithSummary("Check out a file as you");
        g.MapDelete("/files/{id:long}/checkout", async (long id, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
        {
            await work.UndoCheckOut(user, id, ct);
            return Results.NoContent();
        }).WithSummary("Undo your check out");

        g.MapGet("/checkin", (string? repo, ClaimsPrincipal user, WebWork work, CancellationToken ct) => work.Mine(user, repo, ct))
            .WithSummary("Your check outs with their data cards");
        g.MapPost("/checkin/upload", async (string? repo, HttpRequest request, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) throw new PortalProblem(400, "Send the files as a form upload.");
            var form = await request.ReadFormAsync(ct);
            return await work.Inspect(user, repo, form.Files.ToList(), ct);
        }).DisableAntiforgery().WithSummary("Upload saved files. Answers with what each one is and the checks");
        g.MapPost("/checkin", (string? repo, CheckInRequest req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.CheckIn(user, repo, req, ct)).WithSummary("Check in uploaded files and data cards");

        g.MapPost("/files/{id:long}/rollback", (long id, RollbackRequest req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.Rollback(user, id, req, ct)).WithSummary("Make an older version the newest one");
        g.MapPost("/deleted/{id:long}/restore", (long id, RestoreRequest? req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.Restore(user, id, req ?? new RestoreRequest(null), ct)).WithSummary("Bring back a deleted file and the files deleted with it");
        g.MapPost("/files/{id:long}/copy", (long id, CopyRequest req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.Copy(user, id, req, ct)).WithSummary("Copy a part or drawing under a new number");
        g.MapPost("/files/{id:long}/move", (long id, MoveRequest req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.Move(user, id, req, ct)).WithSummary("Move or rename a file nothing else uses");

        g.MapGet("/files/{id:long}/release-plan", (long id, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.PlanRelease(user, id, ct)).WithSummary("Next revision, problems and the exports a website release needs");
        g.MapPost("/files/{id:long}/web-release", (long id, WebReleaseRequest req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
            work.Release(user, id, req, ct)).WithSummary("Release from the website. Upload the exports after");

        g.MapGet("/releases/{id:long}/exports", (long id, WebWork work, CancellationToken ct) => work.ReleaseExports(id, ct))
            .WithSummary("The shop files a release needs and how to make them");

        g.MapPost("/files/{id:long}/ask", async (long id, AskRequest? req, ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
        {
            await work.Ask(user, id, req?.Message, ct);
            return Results.NoContent();
        }).WithSummary("Ask the person who has a file to check it in");
        g.MapGet("/notifications", (ClaimsPrincipal user, WebWork work, CancellationToken ct) => work.Notifications(user, ct));
        g.MapPost("/notifications/read", async (ClaimsPrincipal user, WebWork work, CancellationToken ct) =>
        {
            await work.MarkRead(user, ct);
            return Results.NoContent();
        });

        g.MapGet("/files/{id:long}/download-set", async (long id, HttpContext ctx, DownloadSet sets, PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var files = await sets.WithReferences(id, ct);
            var name = Path.GetFileNameWithoutExtension(VaultPaths.FileName(files.First(v => v.FileId == id).Path)) + ".zip";
            return sets.Zip(ctx, name, files, o.Value.VaultPathForPc, ct);
        }).WithSummary("Zip of a file and every file it uses, in vault folders");
        g.MapGet("/tree/download", async (string? repo, string path, HttpContext ctx, DownloadSet sets, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var files = await sets.Folder(repo, path, ct);
            var name = VaultPaths.FileName(path.Trim('/')) + ".zip";
            return sets.Zip(ctx, name, files, o.Value.VaultPathForPc, ct);
        }).WithSummary("Zip of a vault folder");

        g.MapGet("/card-rules", async (string? repo, PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var r = o.Value.CanonicalRepo(repo);
            var json = await db.Settings.AsNoTracking().Where(s => s.Repo == r).OrderByDescending(s => s.Seq).Select(s => s.Json).FirstOrDefaultAsync(ct)
                ?? throw new PortalProblem(503, "The portal has not read the vault settings yet.");
            var rules = CardRules.Parse(json.RootElement);
            return new { fields = rules.Fields, lists = rules.Lists, example = rules.Example(), vaultPath = o.Value.VaultPathForPc };
        }).WithSummary("Data card fields and choices");

        g.MapGet("/templates", async (string? repo, PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var r = o.Value.CanonicalRepo(repo);
            var dir = o.Value.TemplatesDir.Trim('/').ToLower() + "/";
            var rows = await db.Files.AsNoTracking().Where(f => f.Repo == r && !f.Deleted && f.Path.ToLower().StartsWith(dir))
                .OrderBy(f => f.Path).Select(f => new { f.Id, f.Name, f.Path }).ToListAsync(ct);
            return rows.Select(f => new TemplateDto(f.Id, f.Name, f.Path, Path.GetExtension(f.Name).ToLowerInvariant() switch
            {
                ".prtdot" => "part",
                ".asmdot" => "assembly",
                ".drwdot" => "drawing",
                _ => "other",
            })).ToList();
        }).WithSummary("Approved SOLIDWORKS templates");
    }
}

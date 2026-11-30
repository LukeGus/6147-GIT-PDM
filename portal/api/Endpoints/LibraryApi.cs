using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Auth;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Numbers;
using Pdm.Portal.Queries;
using Pdm.Portal.Storage;

namespace Pdm.Portal.Endpoints;

public sealed record LibraryRequestBody(string? Repo, string Vendor, string VendorPn, string Name, string Category,
    string? Material, string? SourcePage, string? Url);
public sealed record LibraryFinishBody(string? Path, string? Error);
public sealed record LibraryRequestDto(long Id, string Status, string Vendor, string VendorPn, string Name, string Category,
    string? Material, string? SourcePage, string? Url, string? FileName, long? FileSize, string? FileSha256,
    string RequestedBy, DateTimeOffset RequestedAt, string? ClaimedBy, DateTimeOffset? ClaimedAt, string? ResultPath,
    string? Error, DateTimeOffset? FinishedAt);

// Ask for a part to be added to the library from the website or the add-in. A STEP file can only become a
// SOLIDWORKS part inside SOLIDWORKS, so an add-in claims the request, converts it and checks it in.
public static partial class LibraryApi
{
    public const string Upload = "upload", Waiting = "waiting", Working = "working", Done = "done", Failed = "failed";
    public static readonly TimeSpan ClaimTimeout = TimeSpan.FromMinutes(30);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,39}$")]
    private static partial Regex Pn();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 .#-]{0,59}$")]
    private static partial Regex Words();

    public static string? Problem(LibraryRequestBody b)
    {
        if (!Words().IsMatch(b.Vendor?.Trim() ?? "")) return "Pick or type the vendor, like REV Robotics.";
        if (!Pn().IsMatch(b.VendorPn?.Trim() ?? "")) return "Type the vendor part number using letters, numbers, dots and dashes, like REV-21-1650.";
        if (!Words().IsMatch(b.Name?.Trim() ?? "")) return "Type a short name using letters, numbers, spaces, dots, # and dashes, like NEO Vortex.";
        if (!LibraryIndex.Categories.Contains(b.Category ?? "")) return "Pick a category.";
        if (!string.IsNullOrWhiteSpace(b.Material) && !Words().IsMatch(b.Material.Trim())) return "Type the material in plain words, like Aluminum.";
        if (!string.IsNullOrWhiteSpace(b.SourcePage) && !Https(b.SourcePage)) return "The product page must be an https:// link.";
        if (!string.IsNullOrWhiteSpace(b.Url) && !Https(b.Url)) return "The download link must start with https://.";
        return null;
    }

    public static bool Https(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo);

    // STEP text or a ZIP, judged by the first bytes.
    public static bool StepOrZip(byte[] head)
    {
        if (head.Length >= 2 && head[0] == 'P' && head[1] == 'K') return true;
        var text = System.Text.Encoding.ASCII.GetString(head).TrimStart('﻿', ' ', '\r', '\n', '\t');
        return text.StartsWith("ISO-10303-21;", StringComparison.Ordinal);
    }

    public static LibraryRequestDto Dto(LibraryRequest r) => new(r.Id, r.Status, r.Vendor, r.VendorPn, r.Name, r.Category, r.Material,
        r.SourcePage, r.Url, r.FileName, r.FileSize, r.FileSha256, r.RequestedBy, r.RequestedAt, r.ClaimedBy, r.ClaimedAt,
        r.ResultPath, r.Error, r.FinishedAt);

    private static string FilePath(PortalOptions o, long id) => Path.Combine(o.DataDir, "files", "library-requests", id + ".bin");

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/library/requests").WithTags("Library");

        g.MapGet("", async (string? repo, PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            repo = o.Value.CanonicalRepo(repo);
            var since = DateTimeOffset.UtcNow.AddDays(-14);
            var rows = await db.LibraryRequests.AsNoTracking()
                .Where(r => r.Repo == repo && (r.Status != Done || r.FinishedAt > since))
                .OrderByDescending(r => r.Id).Take(100).ToListAsync(ct);
            return rows.Select(Dto).ToList();
        }).WithSummary("Library requests: waiting, being made, and finished in the last two weeks");

        g.MapPost("", async (LibraryRequestBody b, ClaimsPrincipal user, PortalDb db, QueryService qs, IOptions<PortalOptions> o,
            EventHub hub, CancellationToken ct) =>
        {
            if (Problem(b) is { } bad) throw new PortalProblem(400, bad);
            var repo = o.Value.CanonicalRepo(b.Repo);
            var vendor = b.Vendor.Trim();
            var pn = b.VendorPn.Trim();
            var have = (await qs.Library(repo, ct)).FirstOrDefault(i =>
                string.Equals(i.Vendor, vendor, StringComparison.OrdinalIgnoreCase) && string.Equals(i.VendorPn, pn, StringComparison.OrdinalIgnoreCase));
            if (have != null) throw new PortalProblem(409, $"This part is already in the library: {have.Name ?? have.File.Name}.");
            var open = await db.LibraryRequests.AnyAsync(r => r.Repo == repo && r.Status != Done && r.Status != Failed &&
                r.Vendor.ToLower() == vendor.ToLower() && r.VendorPn.ToLower() == pn.ToLower(), ct);
            if (open) throw new PortalProblem(409, "Someone already asked for this part. It is waiting to be made.");
            var me = user.User();
            var row = new LibraryRequest
            {
                Repo = repo, Status = string.IsNullOrWhiteSpace(b.Url) ? Upload : Waiting, Vendor = vendor, VendorPn = pn, Name = b.Name.Trim(),
                Category = b.Category, Material = string.IsNullOrWhiteSpace(b.Material) ? null : b.Material.Trim(),
                SourcePage = string.IsNullOrWhiteSpace(b.SourcePage) ? null : b.SourcePage.Trim(),
                Url = string.IsNullOrWhiteSpace(b.Url) ? null : b.Url.Trim(), RequestedBy = me, RequestedAt = DateTimeOffset.UtcNow,
            };
            db.LibraryRequests.Add(row);
            if (row.Status == Waiting) ActivityLog.Add(db, "library", me, repo, $"{me} asked to add {vendor} {pn} {row.Name} to the library");
            await db.SaveChangesAsync(ct);
            if (row.Status == Waiting) hub.Publish(new PortalEvent("library", repo, me, null, null, row.Name));
            return Dto(row);
        }).WithSummary("Ask for a part to be added to the library. Send the STEP or ZIP next with PUT .../file, or give a download link");

        g.MapPut("/{id:long}/file", async (long id, string? name, HttpContext http, ClaimsPrincipal user, PortalDb db, FileStore store,
            IOptions<PortalOptions> o, EventHub hub, CancellationToken ct) =>
        {
            var row = await db.LibraryRequests.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new PortalProblem(404, "That request was not found.");
            if (row.RequestedBy != user.User()) throw new PortalProblem(403, "Only the person who asked can add the file.");
            if (row.Status != Upload) throw new PortalProblem(409, "This request already has its file.");
            var file = (name ?? "").Trim();
            if (!(file.EndsWith(".step", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".stp", StringComparison.OrdinalIgnoreCase) ||
                  file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) || file.Length > 150 || file.IndexOfAny(['/', '\\']) >= 0)
                throw new PortalProblem(400, "Pick a .step, .stp or .zip file.");
            if (http.Request.ContentLength > o.Value.MaxCheckInBytes)
                throw new PortalProblem(413, $"The file is too big. The limit is {o.Value.MaxCheckInMb} MB.");
            var path = FilePath(o.Value, id);
            var (size, sha) = await store.Save(path, http.Request.Body, o.Value.MaxCheckInBytes, ct);
            if (!StepOrZip(await Pdm.Portal.Web.UploadChecks.Head(path, ct)))
            {
                File.Delete(path);
                throw new PortalProblem(400, "This is not a STEP or ZIP file. Pick the STEP download from the vendor.");
            }
            row.FileName = file; row.FileSize = size; row.FileSha256 = sha; row.Status = Waiting;
            ActivityLog.Add(db, "library", row.RequestedBy, row.Repo, $"{row.RequestedBy} asked to add {row.Vendor} {row.VendorPn} {row.Name} to the library");
            await db.SaveChangesAsync(ct);
            hub.Publish(new PortalEvent("library", row.Repo, row.RequestedBy, null, null, row.Name));
            return Dto(row);
        }).WithSummary("Upload the STEP or ZIP for a library request (raw body)");

        g.MapGet("/{id:long}/file", async (long id, PortalDb db, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var row = await db.LibraryRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            var path = FilePath(o.Value, id);
            if (row?.FileName == null || !File.Exists(path)) return Results.NotFound();
            return Results.File(path, "application/octet-stream", row.FileName);
        }).WithSummary("Download the STEP or ZIP of a library request");

        g.MapPost("/{id:long}/claim", async (long id, ClaimsPrincipal user, PortalDb db, CancellationToken ct) =>
        {
            var me = user.User();
            var stale = DateTimeOffset.UtcNow - ClaimTimeout;
            // One update, so two add-ins cannot both take the same request.
            var n = await db.LibraryRequests.Where(r => r.Id == id && (r.Status == Waiting || (r.Status == Working && r.ClaimedAt < stale)))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, Working).SetProperty(r => r.ClaimedBy, me)
                    .SetProperty(r => r.ClaimedAt, DateTimeOffset.UtcNow).SetProperty(r => r.Error, (string?)null), ct);
            if (n == 0) throw new PortalProblem(409, "Someone else is already making this part.");
            return Dto(await db.LibraryRequests.AsNoTracking().FirstAsync(r => r.Id == id, ct));
        }).WithSummary("Take a waiting request to convert it in SOLIDWORKS");

        g.MapPost("/{id:long}/finish", async (long id, LibraryFinishBody b, ClaimsPrincipal user, PortalDb db, Membership membership,
            Pdm.Portal.Web.WebWork work, IOptions<PortalOptions> o, EventHub hub, CancellationToken ct) =>
        {
            var me = user.User();
            var row = await db.LibraryRequests.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new PortalProblem(404, "That request was not found.");
            if (row.Status != Working || (row.ClaimedBy != me && !(await membership.Get(me, ct)).Admin))
                throw new PortalProblem(409, "This request is not being made by you.");
            var ok = string.IsNullOrWhiteSpace(b.Error);
            if (ok && string.IsNullOrWhiteSpace(b.Path)) throw new PortalProblem(400, "Send the path of the new part.");
            row.Status = ok ? Done : Failed;
            row.ResultPath = ok ? b.Path!.Trim() : null;
            row.Error = ok ? null : b.Error!.Trim()[..Math.Min(b.Error.Trim().Length, 500)];
            row.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            if (ok) File.Delete(FilePath(o.Value, id));
            var text = ok ? $"{row.Name} is in the library now." : $"{row.Name} could not be added to the library: {row.Error}";
            if (row.RequestedBy != me) await work.Notify(row.RequestedBy, "library", me, row.Repo, null, row.ResultPath, text, ct);
            hub.Publish(new PortalEvent("library", row.Repo, me, row.ResultPath, null, text));
            return Dto(row);
        }).WithSummary("Say a claimed request is done (with the new part's path) or failed (with the reason)");

        g.MapPost("/{id:long}/retry", async (long id, ClaimsPrincipal user, PortalDb db, Membership membership, CancellationToken ct) =>
        {
            var me = user.User();
            var row = await db.LibraryRequests.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new PortalProblem(404, "That request was not found.");
            if (row.RequestedBy != me && !(await membership.Get(me, ct)).Admin) throw new PortalProblem(403, "Only the person who asked or an admin can do that.");
            if (row.Status != Failed) throw new PortalProblem(409, "Only a failed request can be tried again.");
            row.Status = Waiting; row.Error = null; row.ClaimedBy = null; row.ClaimedAt = null; row.FinishedAt = null;
            await db.SaveChangesAsync(ct);
            return Dto(row);
        }).WithSummary("Try a failed request again");

        g.MapDelete("/{id:long}", async (long id, ClaimsPrincipal user, PortalDb db, Membership membership, IOptions<PortalOptions> o,
            CancellationToken ct) =>
        {
            var me = user.User();
            var row = await db.LibraryRequests.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new PortalProblem(404, "That request was not found.");
            if (row.RequestedBy != me && !(await membership.Get(me, ct)).Admin) throw new PortalProblem(403, "Only the person who asked or an admin can do that.");
            if (row.Status == Working) throw new PortalProblem(409, "Someone is making this part right now. Try again in a few minutes.");
            db.LibraryRequests.Remove(row);
            await db.SaveChangesAsync(ct);
            File.Delete(FilePath(o.Value, id));
            return Results.NoContent();
        }).WithSummary("Cancel a library request");
    }
}

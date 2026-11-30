using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pdm.Portal.Admin;

namespace Pdm.Portal.Tests.Integration;

// The endpoints the web app (G6) added.
[Collection("portal")]
[Trait("Category", "Integration")]
public class WebApiTests(PortalFixture f)
{
    private const string Folder = "2027/Robot/Intake";
    private static string PassA => TestEnv.Need("PASS_A");
    private static void Need() => Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);

    private async Task<long> FileId(string path)
    {
        var e = await Json.Read(await f.A.GetAsync($"/api/files/by-path?path={Uri.EscapeDataString(path)}"));
        return e.GetProperty("file").GetProperty("id").GetInt64();
    }

    private static StringContent Put(object o) => Json.Body(o);

    private sealed class PausedUpload : HttpContent
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync("%PDF-1.4 test"u8.ToArray());
            Started.TrySetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Tree_lists_folders_from_git_and_files_with_counts()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/TreeTest/6147-27-IN-0801 Plate.SLDPRT";
        a.Cad(p, "6147-27-IN-0801");
        await a.CommitPush("Add plate");
        await f.Index();

        var root = await Json.Read(await f.A.GetAsync("/api/tree"));
        var names = root.GetProperty("folders").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        Assert.Contains("2027", names);
        Assert.Contains("Library", names);
        Assert.DoesNotContain("01 Library", names);
        Assert.DoesNotContain(".pdm", names);

        var robot = await Json.Read(await f.A.GetAsync("/api/tree?path=2027/Robot"));
        Assert.Contains(robot.GetProperty("folders").EnumerateArray(), x => x.GetProperty("name").GetString() == "Main Assembly");
        var intake = robot.GetProperty("folders").EnumerateArray().First(x => x.GetProperty("name").GetString() == "Intake");
        Assert.True(intake.GetProperty("files").GetInt32() >= 1);
        Assert.Contains(robot.GetProperty("folders").EnumerateArray(), x => x.GetProperty("name").GetString() == "Drivetrain");

        var here = await Json.Read(await f.A.GetAsync($"/api/tree?path={Uri.EscapeDataString(Folder + "/TreeTest")}"));
        var file = Assert.Single(here.GetProperty("files").EnumerateArray());
        Assert.Equal("6147-27-IN-0801", file.GetProperty("file").GetProperty("number").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await f.A.GetAsync("/api/tree?path=No/Such/Folder")).StatusCode);

        var all = await Json.Read(await f.A.GetAsync("/api/tree/overview"));
        Assert.Equal(2027, all.GetProperty("season").GetInt32());
        Assert.Contains(all.GetProperty("subsystems").EnumerateArray(), x => x.GetProperty("code").GetString() == "IN" &&
            x.GetProperty("path").GetString() == "2027/Robot/Intake");
        Assert.DoesNotContain(all.GetProperty("subsystems").EnumerateArray(), x => x.GetProperty("path").GetString() == "Library");
        var folders = all.GetProperty("folders").EnumerateArray().ToList();
        var tree = folders.First(x => x.GetProperty("path").GetString() == Folder + "/TreeTest");
        Assert.Equal(1, tree.GetProperty("files").GetInt32());
        Assert.False(string.IsNullOrEmpty(tree.GetProperty("lastBy").GetString()));
        var season = folders.First(x => x.GetProperty("path").GetString() == "2027");
        Assert.True(season.GetProperty("files").GetInt32() >= 1);
        Assert.Contains(folders, x => x.GetProperty("path").GetString() == "2027/Robot/Drivetrain");
        Assert.DoesNotContain(folders, x => x.GetProperty("path").GetString()!.StartsWith(".pdm"));
    }

    [Fact]
    public async Task Library_lists_library_parts_with_category_vendor_and_etag()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = "Library/Electronics/Motors/6147-27-LB-0901 CTRE WCP-0940 Kraken X60.SLDPRT";
        a.Cad(p, "6147-27-LB-0901", new Dictionary<string, string>
        {
            ["Number"] = "6147-27-LB-0901", ["Name"] = "Kraken X60", ["Designer"] = f.UserA, ["Subsystem"] = "Library",
            ["Revision"] = "A", ["Vendor"] = "CTRE", ["Vendor PN"] = "WCP-0940",
            ["Source"] = "https://store.ctr-electronics.com/products/kraken-x60",
        });
        a.Cad(Folder + "/LibraryTest/6147-27-IN-0901 Plate.SLDPRT", "6147-27-IN-0901");
        await a.CommitPush("Add library test part");
        await f.Index();

        var res = await f.A.GetAsync("/api/library");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var items = (await Json.Read(res)).EnumerateArray().ToList();
        var item = Assert.Single(items, x => x.GetProperty("file").GetProperty("path").GetString() == p);
        Assert.Equal("Electronics", item.GetProperty("group").GetString());
        Assert.Equal("Motors", item.GetProperty("category").GetString());
        Assert.Equal("CTRE", item.GetProperty("vendor").GetString());
        Assert.Equal("WCP-0940", item.GetProperty("vendorPn").GetString());
        Assert.StartsWith("https://store.ctr-electronics.com/", item.GetProperty("source").GetString());
        Assert.DoesNotContain(items, x => x.GetProperty("file").GetProperty("path").GetString()!.StartsWith(Folder));

        using var again = new HttpRequestMessage(HttpMethod.Get, "/api/library");
        again.Headers.IfNoneMatch.Add(res.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await f.A.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task Library_request_goes_from_upload_to_waiting_to_done_and_tells_the_asker()
    {
        Need();
        var pn = "TEST-" + Random.Shared.Next(100000, 999999);
        var made = await Json.Read(await f.A.PostAsync("/api/library/requests", Json.Body(new
        {
            vendor = "CTRE", vendorPn = pn, name = "Test Motor", category = "Electronics/Motors",
            sourcePage = "https://store.ctr-electronics.com/products/kraken-x60",
        })));
        var id = made.GetProperty("id").GetInt64();
        Assert.Equal("upload", made.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.PostAsync("/api/library/requests", Json.Body(new
        {
            vendor = "ctre", vendorPn = pn.ToLowerInvariant(), name = "Again", category = "Electronics/Motors",
        }))).StatusCode);

        var html = new ByteArrayContent("<html>blocked</html>"u8.ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await f.A.PutAsync($"/api/library/requests/{id}/file?name=motor.step", html)).StatusCode);
        var stepBytes = "ISO-10303-21;\nHEADER;\nENDSEC;\n"u8.ToArray();
        Assert.Equal(HttpStatusCode.Forbidden, (await f.B.PutAsync($"/api/library/requests/{id}/file?name=motor.step", new ByteArrayContent(stepBytes))).StatusCode);
        var waiting = await Json.Read(await f.A.PutAsync($"/api/library/requests/{id}/file?name=motor.step", new ByteArrayContent(stepBytes)));
        Assert.Equal("waiting", waiting.GetProperty("status").GetString());
        Assert.Equal(stepBytes, await f.B.GetByteArrayAsync($"/api/library/requests/{id}/file"));

        var list = await Json.Read(await f.B.GetAsync("/api/library/requests"));
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("id").GetInt64() == id);
        Assert.Equal("working", (await Json.Read(await f.B.PostAsync($"/api/library/requests/{id}/claim", null))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await f.A.PostAsync($"/api/library/requests/{id}/claim", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await f.A.DeleteAsync($"/api/library/requests/{id}")).StatusCode);
        var path = "Library/Electronics/Motors/6147-27-LB-0999 CTRE " + pn + " Test Motor.SLDPRT";
        var done = await Json.Read(await f.B.PostAsync($"/api/library/requests/{id}/finish", Json.Body(new { path })));
        Assert.Equal("done", done.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await f.B.GetAsync($"/api/library/requests/{id}/file")).StatusCode);
        var notes = await Json.Read(await f.A.GetAsync("/api/notifications"));
        Assert.Contains("Test Motor is in the library now.", notes.ToString());
    }

    [Fact]
    public async Task Download_gives_the_real_bytes_of_old_and_new_versions()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/DownloadTest/6147-27-IN-0811 Spacer.SLDPRT";
        a.Cad(p, "6147-27-IN-0811");
        await a.CommitPush("Add spacer");
        var first = await File.ReadAllBytesAsync(Path.Combine(a.Dir, p));
        a.Cad(p, "6147-27-IN-0811");
        await a.CommitPush("Change spacer");
        var second = await File.ReadAllBytesAsync(Path.Combine(a.Dir, p));
        await f.Index();
        var id = await FileId(p);

        var history = await Json.Read(await f.A.GetAsync($"/api/files/{id}/history"));
        var versions = history.EnumerateArray().ToList();
        Assert.Equal(2, versions.Count);
        var newest = await f.A.GetAsync($"/api/files/{id}/versions/{versions[0].GetProperty("id").GetInt64()}/download");
        Assert.Equal(second, await (await Ok(newest)).ReadAsByteArrayAsync());
        Assert.Equal("6147-27-IN-0811 Spacer.SLDPRT", newest.Content.Headers.ContentDisposition?.FileNameStar
            ?? newest.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(second, await f.A.GetByteArrayAsync($"/api/files/{id}/download"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.GetAsync($"/api/files/{id}/download")).StatusCode);
        var old = await f.A.GetAsync($"/api/files/{id}/versions/{versions[1].GetProperty("id").GetInt64()}/download");
        Assert.Equal(first, await (await Ok(old)).ReadAsByteArrayAsync());
        Assert.Contains(versions[1].GetProperty("commit").GetString()![..7],
            old.Content.Headers.ContentDisposition?.FileNameStar ?? old.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal(HttpStatusCode.NotFound, (await f.A.GetAsync($"/api/files/{id}/versions/999999999/download")).StatusCode);
    }

    [Fact]
    public async Task Portal_delete_keeps_history_and_respects_active_checkouts_and_revisions()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        const string path = Folder + "/PortalDelete/6147-27-IN-0841 Spacer.SLDPRT";
        const string released = Folder + "/PortalDelete/6147-27-IN-0842 Bracket.SLDPRT";
        const string archived = "Archive/6147-27-IN-0843 Archived.SLDPRT";
        const string revising = Folder + "/PortalDelete/6147-27-IN-0844 Plate.SLDPRT";
        a.Cad(path, "6147-27-IN-0841");
        a.Cad(released, "6147-27-IN-0842");
        a.Cad(archived, "6147-27-IN-0843");
        a.Cad(revising, "6147-27-IN-0844");
        await a.CommitPush("Seed portal deletion test");
        await f.Index();
        var id = await FileId(path);
        async Task<long> Version(long fileId) =>
            (await Json.Read(await f.A.GetAsync($"/api/files/{fileId}"))).GetProperty("latest").GetProperty("id").GetInt64();

        var version = await Version(id);
        var url = $"/api/files/{id}?versionId={version}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Outsider.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.DeleteAsync($"/api/files/{id}?versionId={version + 1}")).StatusCode);

        await a.Run("lfs", "lock", path);
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.DeleteAsync(url)).StatusCode);
        await a.Run("lfs", "unlock", path);

        var releasedId = await FileId(released);
        var release = await Json.Read(await f.A.PostAsync($"/api/files/{releasedId}/release", Put(new { comment = "Keep this revision in history" })));
        var releaseId = release.GetProperty("id").GetInt64();
        var releasedUrl = $"/api/files/{releasedId}?versionId={await Version(releasedId)}";
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.DeleteAsync(releasedUrl)).StatusCode);
        await Ok(await f.B.DeleteAsync(releasedUrl + "&confirmReleased=true"));
        var releases = await Json.Read(await f.A.GetAsync($"/api/files/{releasedId}/releases"));
        Assert.Equal(releaseId, Assert.Single(releases.EnumerateArray()).GetProperty("id").GetInt64());
        var done = await Json.Read(await f.A.GetAsync("/api/done"));
        Assert.DoesNotContain(done.EnumerateArray().SelectMany(group => group.GetProperty("items").EnumerateArray()),
            item => item.GetProperty("releaseId").GetInt64() == releaseId);

        var revisingId = await FileId(revising);
        await Json.Read(await f.A.PostAsync($"/api/files/{revisingId}/release", Put(new { comment = "First revision" })));
        await Json.Read(await f.A.PostAsync($"/api/files/{revisingId}/revise", Put(new { reason = "Active edit" })));
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.DeleteAsync($"/api/files/{revisingId}?versionId={await Version(revisingId)}")).StatusCode);
        var archiveId = await FileId(archived);
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.DeleteAsync($"/api/files/{archiveId}?versionId={await Version(archiveId)}")).StatusCode);

        await Ok(await f.B.DeleteAsync(url));
        Assert.Equal(HttpStatusCode.NoContent, (await f.B.DeleteAsync(url)).StatusCode);
        var deleted = await Json.Read(await f.A.GetAsync("/api/deleted"));
        var row = Assert.Single(deleted.EnumerateArray(), x => x.GetProperty("fileId").GetInt64() == id);
        Assert.Equal(f.UserB, row.GetProperty("deletedBy").GetString());
        var gitea = f.App.Services.GetRequiredService<Pdm.Portal.Gitea.GiteaClient>();
        Assert.DoesNotContain(await gitea.ListLocks(f.Repo, CancellationToken.None), item => item.Path == path);
        Assert.Null(await gitea.ReadText(f.Repo, Pdm.Portal.Indexing.VaultPaths.CadToMeta(path), CancellationToken.None));
        var old = await f.A.GetAsync($"/api/files/{id}/versions/{version}/download");
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(a.Dir, path)), await (await Ok(old)).ReadAsByteArrayAsync());

        Assert.Null((await f.Reindex()).Error);
        var rebuilt = await Json.Read(await f.A.GetAsync("/api/deleted"));
        var rebuiltId = Assert.Single(rebuilt.EnumerateArray(), item => item.GetProperty("path").GetString() == released)
            .GetProperty("fileId").GetInt64();
        releases = await Json.Read(await f.A.GetAsync($"/api/files/{rebuiltId}/releases"));
        Assert.Equal(releaseId, Assert.Single(releases.EnumerateArray()).GetProperty("id").GetInt64());
    }

    private static async Task<HttpContent> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.Content;
    }

    [Fact]
    public async Task Shop_groups_released_parts_by_process_and_keeps_made_marks()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/ShopTest/6147-27-IN-0821 Gusset.SLDPRT";
        a.Cad(p, "6147-27-IN-0821");
        var commit = await a.CommitPush("Add gusset");
        await f.Index();
        var id = await FileId(p);
        var releaseRequest = new { commit, comment = "Cut 4", expectedRevision = "A", exportPending = true };
        var rel = await Json.Read(await f.A.PostAsync($"/api/files/{id}/release", Json.Body(releaseRequest)));
        var relId = rel.GetProperty("id").GetInt64();
        Assert.Equal("Pending", rel.GetProperty("packageStatus").GetString());
        var repeated = await Json.Read(await f.A.PostAsync($"/api/files/{id}/release", Json.Body(releaseRequest)));
        Assert.Equal(relId, repeated.GetProperty("id").GetInt64());
        // Made works before the exports arrive, so a missing file never holds up the shop.
        Assert.True((await Json.Read(await f.A.PutAsync($"/api/done/{relId}/made", Put(new { made = true })))).GetProperty("made").GetBoolean());
        await Json.Read(await f.A.PutAsync($"/api/done/{relId}/made", Put(new { made = false })));
        Assert.Equal(HttpStatusCode.NoContent, (await f.A.PostAsync($"/api/releases/{relId}/done/failed", null)).StatusCode);
        var failed = await Json.Read(await f.A.GetAsync($"/api/releases/{relId}"));
        Assert.Equal("NeedsAttention", failed.GetProperty("packageStatus").GetString());
        const string name = "6147-27-IN-0821 Gusset.pdf";
        using var pdf = new PausedUpload();
        var upload = f.A.PutAsync($"/api/releases/{relId}/done/{Uri.EscapeDataString(name)}", pdf);
        try
        {
            await pdf.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var reserved = await Json.Read(await f.B.PostAsync("/api/numbers", Put(new { subsystem = "IN", kind = "part" })));
            Assert.StartsWith("6147-27-IN-", reserved.GetProperty("number").GetString());
            Assert.False(upload.IsCompleted);
        }
        finally { pdf.Resume.TrySetResult(); }
        var uploaded = await Json.Read(await upload);
        Assert.Equal(HttpStatusCode.Conflict, (await f.A.PostAsync($"/api/releases/{relId}/done/complete",
            Json.Body(new { files = new Dictionary<string, string> { [name] = new string('0', 64) } }))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await f.A.PostAsync($"/api/releases/{relId}/done/complete",
            Json.Body(new { files = new Dictionary<string, string> { [name] = uploaded.GetProperty("sha256").GetString()! } }))).StatusCode);

        var shop = await Json.Read(await f.A.GetAsync("/api/done"));
        var cnc = shop.EnumerateArray().First(g => g.GetProperty("process").GetString() == "CNC router");
        var item = cnc.GetProperty("items").EnumerateArray().First(i => i.GetProperty("releaseId").GetInt64() == relId);
        Assert.False(item.GetProperty("made").GetBoolean());
        Assert.Equal("Ready", item.GetProperty("packageStatus").GetString());
        Assert.Equal("6061-T6", item.GetProperty("material").GetString());
        Assert.Equal("6147-27-IN-0821 Gusset.pdf", item.GetProperty("files")[0].GetProperty("name").GetString());

        var made = await Json.Read(await f.A.PutAsync($"/api/done/{relId}/made", Put(new { made = true })));
        Assert.True(made.GetProperty("made").GetBoolean());
        shop = await Json.Read(await f.B.GetAsync("/api/done"));
        item = shop.EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray())
            .First(i => i.GetProperty("releaseId").GetInt64() == relId);
        Assert.True(item.GetProperty("made").GetBoolean());
        Assert.Equal(f.UserA, item.GetProperty("madeBy").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await f.A.PostAsync("/api/done/archive", null)).StatusCode);
        await Json.Read(await f.B.PostAsync("/api/done/archive", null));
        var active = await Json.Read(await f.A.GetAsync("/api/done"));
        Assert.DoesNotContain(active.EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray()),
            row => row.GetProperty("releaseId").GetInt64() == relId);
        var history = await Json.Read(await f.A.GetAsync("/api/done?archived=true"));
        item = history.EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray())
            .First(i => i.GetProperty("releaseId").GetInt64() == relId);
        Assert.Equal(f.UserA, item.GetProperty("madeBy").GetString());
        Assert.Equal(f.UserA, item.GetProperty("releasedBy").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await f.B.PostAsync($"/api/done/{relId}/reopen", null)).StatusCode);
        active = await Json.Read(await f.A.GetAsync("/api/done"));
        item = active.EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray())
            .First(i => i.GetProperty("releaseId").GetInt64() == relId);
        Assert.False(item.GetProperty("made").GetBoolean());

        var recent = await Json.Read(await f.A.GetAsync("/api/releases?limit=50"));
        Assert.Contains(recent.EnumerateArray(), r => r.GetProperty("release").GetProperty("id").GetInt64() == relId
            && r.GetProperty("current").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await f.A.PutAsync("/api/done/999999999/made", Put(new { made = true }))).StatusCode);
    }

    [Fact]
    public async Task Shared_material_calibrates_density_and_requires_admin_access()
    {
        Need();
        var baseline = await Json.Read(await f.A.GetAsync("/api/materials"));
        var sha = baseline.GetProperty("sha").GetString();
        var profiles = baseline.GetProperty("profiles").EnumerateArray().Select(p => (object)p.Clone()).ToList();
        profiles.Add(new
        {
            name = "Rehearsal PETG 15%", kind = "print", filament = "PETG", printSettings = "15% infill",
            densityKgM3 = 0, sampleGrams = 47.5, sampleCm3 = 50.0
        });
        Assert.Equal(HttpStatusCode.Forbidden, (await f.A.PutAsync("/api/admin/materials", Put(new { sha, profiles }))).StatusCode);
        var saved = await Json.Read(await f.B.PutAsync("/api/admin/materials", Put(new { sha, profiles })));
        var calibrated = saved.GetProperty("profiles").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "Rehearsal PETG 15%");
        Assert.Equal(950, calibrated.GetProperty("densityKgM3").GetDouble());
        Assert.NotEqual(sha, saved.GetProperty("sha").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.PutAsync("/api/admin/materials", Put(new { sha, profiles }))).StatusCode);
    }

    [Fact]
    public async Task Admin_pages_need_admins()
    {
        Need();
        foreach (var url in new[] { "/api/admin/users", "/api/admin/settings", "/api/admin/storage", "/api/admin/clients", "/api/repos" })
            Assert.Equal(HttpStatusCode.Forbidden, (await f.A.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.A.PostAsync("/api/admin/users", Json.Body(new { login = "x1", fullName = "X" }))).StatusCode);

        var storage = await Json.Read(await f.B.GetAsync("/api/admin/storage"));
        Assert.True(storage.GetProperty("diskTotal").GetInt64() > 0);
        Assert.True(storage.GetProperty("vaultSizeOnServer").GetInt64() > 0);
        var repos = await Json.Read(await f.B.GetAsync("/api/repos"));
        Assert.Contains(repos.EnumerateArray(), r => r.GetProperty("vault").GetBoolean());
    }

    [Fact]
    public async Task Add_in_versions_are_recorded_from_the_header()
    {
        Need();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        req.Headers.Add("X-Pdm-Client", "addin/0.6.1");
        await Json.Read(await f.A.SendAsync(req));
        var clients = await Json.Read(await f.B.GetAsync("/api/admin/clients"));
        Assert.Contains(clients.EnumerateArray(), c => c.GetProperty("user").GetString() == f.UserA
            && c.GetProperty("client").GetString() == "addin" && c.GetProperty("version").GetString() == "0.6.1");
    }

    [Fact]
    public async Task Admins_add_reset_turn_off_and_turn_on_people()
    {
        Need();
        const string login = "ptest-person";
        var service = TestEnv.Need("SERVICE_TOKEN");
        using var gitea = new HttpClient { BaseAddress = new Uri(TestEnv.Need("GITEA_URL")) };
        gitea.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("token", service);
        await gitea.DeleteAsync($"api/v1/admin/users/{login}?purge=true");
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest,
                (await f.B.PostAsync("/api/admin/users", Json.Body(new { login = "Bad Name!", fullName = "X" }))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await f.B.PostAsync("/api/admin/users", Json.Body(new { login = "pdm-sneaky", fullName = "X" }))).StatusCode);
            var made = await Json.Read(await f.B.PostAsync("/api/admin/users", Json.Body(new { login, fullName = "Test Person", admin = false })));
            var pw = made.GetProperty("password").GetString()!;
            Assert.True(TempPassword.LooksRight(pw));
            Assert.Equal(HttpStatusCode.Conflict,
                (await f.B.PostAsync("/api/admin/users", Json.Body(new { login, fullName = "Again" }))).StatusCode);

            var users = await Json.Read(await f.B.GetAsync("/api/admin/users"));
            var row = users.EnumerateArray().First(u => u.GetProperty("login").GetString() == login);
            Assert.True(row.GetProperty("team").GetBoolean());
            Assert.False(row.GetProperty("disabled").GetBoolean());
            Assert.Contains(users.EnumerateArray(), u => u.GetProperty("system").GetBoolean());

            var info = JsonDocument.Parse(await gitea.GetStringAsync($"api/v1/users/{login}")).RootElement;
            Assert.Equal("Test Person", info.GetProperty("full_name").GetString());

            var reset = await Json.Read(await f.B.PostAsync($"/api/admin/users/{login}/reset-password", null));
            Assert.NotEqual(pw, reset.GetProperty("password").GetString());

            Assert.Equal(HttpStatusCode.NoContent, (await f.B.PostAsync($"/api/admin/users/{login}/disable", null)).StatusCode);
            users = await Json.Read(await f.B.GetAsync("/api/admin/users"));
            Assert.True(users.EnumerateArray().First(u => u.GetProperty("login").GetString() == login).GetProperty("disabled").GetBoolean());
            Assert.Equal(HttpStatusCode.NoContent, (await f.B.PostAsync($"/api/admin/users/{login}/enable", null)).StatusCode);

            Assert.Equal(HttpStatusCode.BadRequest, (await f.B.PostAsync($"/api/admin/users/{f.UserB}/disable", null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await f.B.PostAsync($"/api/admin/users/{TestEnv.Need("SERVICE_USER")}/reset-password", null)).StatusCode);
        }
        finally
        {
            await gitea.DeleteAsync($"api/v1/admin/users/{login}?purge=true");
        }
    }

    [Fact]
    public async Task Settings_change_is_a_check_in_and_refuses_removing_used_subsystems()
    {
        Need();
        using (var a = await Clone.Make(f.UserA, PassA))
        {
            a.Cad(Folder + "/SettingsTest/6147-27-IN-0831 Pin.SLDPRT", "6147-27-IN-0831");
            await a.CommitPush("Add pin");
        }
        await f.Index();
        var s = await Json.Read(await f.B.GetAsync("/api/admin/settings"));
        var season = s.GetProperty("season").GetInt32();
        var subs = s.GetProperty("subsystems").EnumerateArray()
            .Select(x => new { code = x.GetProperty("code").GetString(), name = x.GetProperty("name").GetString(), folder = x.GetProperty("folder").GetString() })
            .ToList();

        var bad = await f.B.PutAsync("/api/admin/settings", Json.Body(new { season, subsystems = subs.Append(new { code = (string?)"z", name = (string?)"Z", folder = (string?)null }) }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("2 capital letters", await bad.Content.ReadAsStringAsync());

        var added = await Json.Read(await f.B.PutAsync("/api/admin/settings",
            Json.Body(new { season, subsystems = subs.Append(new { code = (string?)"ZZ", name = (string?)"Test Bay", folder = (string?)null }) })));
        var zz = added.GetProperty("subsystems").EnumerateArray().First(x => x.GetProperty("code").GetString() == "ZZ");
        Assert.Equal($"{season}/Robot/ZZ Test Bay", zz.GetProperty("folder").GetString());
        var subsApi = await Json.Read(await f.A.GetAsync("/api/subsystems"));
        Assert.Contains(subsApi.EnumerateArray(), x => x.GetProperty("code").GetString() == "ZZ");
        var gitea = f.App.Services.GetRequiredService<Pdm.Portal.Gitea.GiteaClient>();
        Assert.NotNull(await gitea.ReadText(f.Repo, $"{season}/Robot/ZZ Test Bay/README.txt", CancellationToken.None));
        var settingsFile = await gitea.ReadText(f.Repo, ".pdm/settings.json", CancellationToken.None);
        Assert.NotNull(settingsFile);
        Assert.DoesNotContain("\r", settingsFile.Value.Text);
        var tree = await Json.Read(await f.A.GetAsync($"/api/tree?path={season}/Robot"));
        Assert.Contains(tree.GetProperty("folders").EnumerateArray(), x => x.GetProperty("name").GetString() == "ZZ Test Bay");

        // IN has numbers and files from other tests, so it stays.
        var noIn = await f.B.PutAsync("/api/admin/settings", Json.Body(new
        {
            season,
            subsystems = subs.Where(x => x.code != "IN").Append(new { code = (string?)"ZZ", name = (string?)"Test Bay", folder = (string?)$"{season}/Robot/ZZ Test Bay" }),
        }));
        Assert.Equal(HttpStatusCode.Conflict, noIn.StatusCode);

        var back = await Json.Read(await f.B.PutAsync("/api/admin/settings", Json.Body(new { season, subsystems = subs })));
        Assert.DoesNotContain(back.GetProperty("subsystems").EnumerateArray(), x => x.GetProperty("code").GetString() == "ZZ");
        var activity = await Json.Read(await f.A.GetAsync("/api/activity?limit=200"));
        Assert.Contains(activity.EnumerateArray(), x => x.GetProperty("text").GetString()!.Contains("add ZZ Test Bay"));
    }
    [Fact]
    public async Task Season_save_provisions_layout_and_team_members_can_add_nested_folders()
    {
        Need();
        var settings = await Json.Read(await f.B.GetAsync("/api/admin/settings"));
        var old = settings.GetProperty("season").GetInt32();
        var subsystems = settings.GetProperty("subsystems");
        const int season = 2087;
        try
        {
            await Json.Read(await f.B.PutAsync("/api/admin/settings", Put(new { season, subsystems })));
            var current = await Json.Read(await f.A.GetAsync("/api/season"));
            Assert.Equal(season, current.GetProperty("season").GetInt32());
            Assert.Equal(HttpStatusCode.Conflict, (await f.A.PostAsync("/api/numbers",
                Put(new { subsystem = "IN", kind = "part", season = old }))).StatusCode);
            var started = await Json.Read(await f.A.GetAsync($"/api/tree?path={season}"));
            Assert.Equal(new[] { "Field", "KoP", "Offseason", "Robot" }, started.GetProperty("folders")
                .EnumerateArray().Select(row => row.GetProperty("name").GetString()));
            var parent = $"{season}/Offseason";
            var path = $"{parent}/Projects";
            var request = new { repo = f.Repo, parent, name = "Projects" };
            var created = await Json.Read(await f.A.PostAsync("/api/folders", Put(request)));
            Assert.Equal(path, created.GetProperty("path").GetString());
            await Json.Read(await f.A.PostAsync("/api/folders", Put(request)));
            Assert.Equal(HttpStatusCode.Conflict,
                (await f.A.PostAsync("/api/folders", Put(new { parent, name = "projects" }))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await f.A.PostAsync("/api/folders", Put(new { parent, name = "NUL.txt" }))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await f.A.PostAsync("/api/folders", Put(new { parent = ".pdm", name = "Protected" }))).StatusCode);
            await Json.Read(await f.B.PostAsync("/api/folders", Put(new { parent = path, name = "Current" })));
            var nested = await Json.Read(await f.A.GetAsync($"/api/tree?path={Uri.EscapeDataString(path + "/Current")}"));
            Assert.Empty(nested.GetProperty("files").EnumerateArray());
            await Json.Read(await f.B.PutAsync("/api/admin/settings", Put(new { season, subsystems })));
            await Json.Read(await f.A.GetAsync($"/api/tree?path={Uri.EscapeDataString(path + "/Current")}"));
            await Json.Read(await f.A.PostAsync("/api/folders/delete", Put(new { repo = f.Repo, path })));
            Assert.Equal(HttpStatusCode.NotFound, (await f.A.GetAsync($"/api/tree?path={Uri.EscapeDataString(path)}")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await f.A.PostAsync("/api/folders/delete", Put(new { repo = f.Repo, path = parent }))).StatusCode);
        }
        finally
        {
            await Json.Read(await f.B.PutAsync("/api/admin/settings", Put(new { season = old, subsystems })));
        }
    }
}

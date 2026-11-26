using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pdm.Portal.Data;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Locks;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Tests.Integration;

[Collection("portal")]
[Trait("Category", "Integration")]
public class PortalTests(PortalFixture f)
{
    private const string Folder = "2027/Robot/Intake";
    private static string PassA => TestEnv.Need("PASS_A");
    private static string PassB => TestEnv.Need("PASS_B");
    private static void Need() => Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);

    private async Task<long> FileId(string path)
    {
        var e = await Json.Read(await f.A.GetAsync($"/api/files/by-path?path={Uri.EscapeDataString(path)}"));
        return e.GetProperty("file").GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Sign_in_and_team_rights()
    {
        Need();
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.GetAsync("/api/me")).StatusCode);
        var me = await Json.Read(await f.A.GetAsync("/api/me"));
        Assert.Equal(f.UserA, me.GetProperty("login").GetString());
        Assert.True(me.GetProperty("team").GetBoolean());
        Assert.False(me.GetProperty("admin").GetBoolean());
        var b = await Json.Read(await f.B.GetAsync("/api/me"));
        Assert.True(b.GetProperty("admin").GetBoolean());
        var outsider = await f.Outsider.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Forbidden, outsider.StatusCode);
        Assert.Contains("not on the 6147 team", await outsider.Content.ReadAsStringAsync());
        using var junk = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        junk.Headers.Authorization = new("Bearer", "not-a-real-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.SendAsync(junk)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Anon.GetAsync("/api/health")).StatusCode);
        var cfg = await Json.Read(await f.Anon.GetAsync("/api/auth/config"));
        Assert.Equal("test-addin", cfg.GetProperty("addinClientId").GetString());
        var login = await f.Anon.GetAsync("/api/auth/login?returnUrl=/files");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Contains("code_challenge_method=S256", login.Headers.Location!.ToString());
    }

    [Fact]
    public async Task OpenApi_document_lists_the_endpoints()
    {
        Need();
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.GetAsync("/api/openapi.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Outsider.GetAsync("/api/openapi.json")).StatusCode);
        var doc = await Json.Read(await f.A.GetAsync("/api/openapi.json"));
        var paths = doc.GetProperty("paths");
        foreach (var p in new[] { "/api/numbers", "/api/search", "/api/hooks/check", "/api/events", "/api/files/{id}/bom" })
            Assert.True(paths.TryGetProperty(p, out _), p);
    }

    [Fact]
    public async Task Numbers_are_unique_under_load_and_follow_the_rules()
    {
        Need();
        var asm1 = await Json.Read(await f.A.PostAsync("/api/numbers", Json.Body(new { subsystem = "dt", kind = "assembly" })));
        var n1 = asm1.GetProperty("number").GetString()!;
        Assert.Matches(@"^6147-27-DT-\d\d00$", n1);

        var tasks = Enumerable.Range(0, 50).Select(i =>
            (i % 2 == 0 ? f.A : f.B).PostAsync("/api/numbers", Json.Body(new { subsystem = "DT", kind = "part" })));
        var results = await Task.WhenAll(tasks);
        var numbers = new List<string>();
        foreach (var r in results) numbers.Add((await Json.Read(r)).GetProperty("number").GetString()!);
        Assert.Equal(50, numbers.Distinct().Count());
        Assert.All(numbers, n => Assert.False(n.EndsWith("00")));
        var seqs = numbers.Select(n => int.Parse(n[^4..])).Order().ToList();
        var anchor = int.Parse(n1[^4..]);
        Assert.Equal(Enumerable.Range(anchor + 1, 50).ToList(), seqs);

        var asm2 = await Json.Read(await f.B.PostAsync("/api/numbers", Json.Body(new { subsystem = "DT", kind = "assembly" })));
        Assert.Equal(anchor + 100, int.Parse(asm2.GetProperty("number").GetString()![^4..]));

        Assert.Equal(HttpStatusCode.BadRequest, (await f.A.PostAsync("/api/numbers", Json.Body(new { subsystem = "ZZ", kind = "part" }))).StatusCode);
        var dr = await f.A.PostAsync("/api/numbers", Json.Body(new { subsystem = "DT", kind = "drawing" }));
        Assert.Contains("drawing uses the number", await dr.Content.ReadAsStringAsync());

        var mine = await Json.Read(await f.A.GetAsync("/api/numbers/mine"));
        Assert.True(mine.GetArrayLength() >= 26);

        // A number nobody used for 8 days goes back and is handed out again.
        var first = numbers.OrderBy(n => n).First();
        await f.Db(db => db.Reservations.Where(r => r.Number == first)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReservedAt, DateTimeOffset.UtcNow.AddDays(-8))));
        var expired = await f.Db(db => NumberService.ExpireUnused(db, f.Repo, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal(1, expired);
        // Parts continue after the newest assembly, so ask in a fresh subsystem order: the freed one is below the anchor.
        await f.Db(db => db.Reservations.Where(r => r.Subsystem == "DT" && r.Seq > anchor + 50)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReleasedAt, DateTimeOffset.UtcNow)));
        var again = await Json.Read(await f.A.PostAsync("/api/numbers", Json.Body(new { subsystem = "DT", kind = "part" })));
        Assert.Equal(first, again.GetProperty("number").GetString());
    }

    [Fact]
    public async Task Indexer_stores_versions_properties_references_bom_and_where_used()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var dir = Folder + "/BomTest";
        var p1 = $"{dir}/6147-27-IN-0101 Roller.SLDPRT";
        var p2 = $"{dir}/6147-27-IN-0102 Plate.SLDPRT";
        var asm = $"{dir}/6147-27-IN-0100 Intake.SLDASM";
        a.Cad(p1, "6147-27-IN-0101", new { Description = "Roller", Vendor = "WCP" }, material: "Polycarbonate");
        a.Cad(p2, "6147-27-IN-0102", new { Description = "Side plate" });
        a.Cad(asm, "6147-27-IN-0100", new { Description = "Intake" }, refs:
        [
            new { path = p1, configuration = "Default", quantity = 4 },
            new { path = p2, quantity = 2 },
        ]);
        var c1 = await a.CommitPush("Add intake");
        var res = await f.Index();
        Assert.Null(res.Error);

        var roller = await FileId(p1);
        var detail = await Json.Read(await f.A.GetAsync($"/api/files/{roller}"));
        Assert.Equal("6147-27-IN-0101", detail.GetProperty("file").GetProperty("number").GetString());
        Assert.Equal("Roller", detail.GetProperty("file").GetProperty("description").GetString());
        Assert.Equal("WCP", detail.GetProperty("properties").GetProperty("Vendor").GetString());
        var latest = detail.GetProperty("latest");
        Assert.Equal(c1, latest.GetProperty("commit").GetString());
        Assert.Equal(64, latest.GetProperty("lfsOid").GetString()!.Length);
        Assert.Equal(f.UserA, latest.GetProperty("author").GetString());
        Assert.Equal("Add intake", latest.GetProperty("comment").GetString());

        // Search by number, part of a number, name and property value.
        foreach (var q in new[] { "6147-27-IN-0101", "IN-0101", "roller", "polycarb" })
        {
            var hits = await Json.Read(await f.A.GetAsync($"/api/search?q={Uri.EscapeDataString(q)}"));
            Assert.Contains(hits.EnumerateArray(), h => h.GetProperty("file").GetProperty("id").GetInt64() == roller);
        }

        var asmId = await FileId(asm);
        var bom = await Json.Read(await f.A.GetAsync($"/api/files/{asmId}/bom"));
        Assert.Equal(2, bom.GetArrayLength());
        var row = bom.EnumerateArray().First(r => r.GetProperty("path").GetString() == p1);
        Assert.Equal(4, row.GetProperty("quantity").GetInt32());
        Assert.Equal("CNC router", row.GetProperty("process").GetString());
        Assert.Equal("Polycarbonate", row.GetProperty("material").GetString());
        Assert.Equal("WCP", row.GetProperty("vendor").GetString());

        // Change the quantity, rename the plate, delete nothing yet.
        var p2b = $"{dir}/6147-27-IN-0102 Side Plate.SLDPRT";
        var plateId = await FileId(p2);
        await a.Run("mv", p2, p2b);
        await a.Run("mv", VaultPaths.CadToMeta(p2), VaultPaths.CadToMeta(p2b));
        var metaText = File.ReadAllText(Path.Combine(a.Dir, VaultPaths.CadToMeta(p2b))).Replace(p2, p2b);
        a.Write(VaultPaths.CadToMeta(p2b), Encoding.UTF8.GetBytes(metaText));
        a.Cad(asm, "6147-27-IN-0100", new { Description = "Intake" }, refs:
        [
            new { path = p1, configuration = "Default", quantity = 6 },
            new { path = p2b, quantity = 2 },
        ]);
        var c2 = await a.CommitPush("More rollers, rename plate");
        await f.Index();

        Assert.Equal(plateId, await FileId(p2b));
        var now = await Json.Read(await f.A.GetAsync($"/api/files/{asmId}/bom"));
        Assert.Equal(6, now.EnumerateArray().First(r => r.GetProperty("path").GetString() == p1).GetProperty("quantity").GetInt32());
        var old = await Json.Read(await f.A.GetAsync($"/api/files/{asmId}/bom?commit={c1}"));
        Assert.Equal(4, old.EnumerateArray().First(r => r.GetProperty("path").GetString() == p1).GetProperty("quantity").GetInt32());
        Assert.Contains(old.EnumerateArray(), r => r.GetProperty("path").GetString() == p2);

        var used = await Json.Read(await f.A.GetAsync($"/api/files/{roller}/where-used"));
        Assert.Equal(asmId, used.EnumerateArray().Single().GetProperty("fileId").GetInt64());
        var usedOld = await Json.Read(await f.A.GetAsync($"/api/files/{plateId}/where-used?commit={c1}"));
        Assert.Single(usedOld.EnumerateArray());

        var hist = await Json.Read(await f.A.GetAsync($"/api/files/{asmId}/history"));
        Assert.Equal(new[] { c2, c1 }, hist.EnumerateArray().Select(v => v.GetProperty("commit").GetString()).ToArray());
        var plateHist = await Json.Read(await f.A.GetAsync($"/api/files/{plateId}/history"));
        Assert.Equal("R", plateHist[0].GetProperty("change").GetString());

        // Numbers in files count as used.
        var usedRes = await f.Db(db => db.Reservations.FirstOrDefaultAsync(r => r.Number == "6147-27-IN-0101" && r.ReleasedAt == null));
        Assert.NotNull(usedRes?.UsedAt);
    }

    [Fact]
    public async Task Deleted_files_and_bad_meta_show_up()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var dir = Folder + "/DeleteTest";
        var p = $"{dir}/6147-27-IN-0201 Spacer.SLDPRT";
        a.Cad(p, "6147-27-IN-0201");
        var bad = $"{dir}/Broken.SLDPRT";
        a.Cad(bad, null);
        a.Write(VaultPaths.CadToMeta(bad), Encoding.UTF8.GetBytes("{\"schemaVersion\": 1, \"path\": \"wrong\"}"));
        var c1 = await a.CommitPush("Add spacer");
        await f.Index();
        var id = await FileId(p);
        var badId = await FileId(bad);
        var badHist = await Json.Read(await f.A.GetAsync($"/api/files/{badId}/history"));
        Assert.Contains("schema", badHist[0].GetProperty("metaError").GetString());
        var act = await Json.Read(await f.A.GetAsync("/api/activity?limit=50"));
        Assert.Contains(act.EnumerateArray(), x => x.GetProperty("type").GetString() == "warning" &&
            x.GetProperty("text").GetString()!.Contains("Broken.SLDPRT"));

        await a.Run("rm", "-q", "--", p, VaultPaths.CadToMeta(p));
        var c2 = await a.CommitPush("Remove spacer");
        await f.Index();
        var del = await Json.Read(await f.A.GetAsync("/api/deleted"));
        var row = del.EnumerateArray().Single(x => x.GetProperty("fileId").GetInt64() == id);
        Assert.Equal(c2, row.GetProperty("deletedInCommit").GetString());
        Assert.Equal(c1, row.GetProperty("restoreFromCommit").GetString());
        Assert.Contains($"git restore --source={c1}", row.GetProperty("restoreCommand").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await f.A.GetAsync($"/api/files/by-path?path={Uri.EscapeDataString(p)}")).StatusCode);

        const string purge = "/api/admin/deleted/purge";
        Assert.Equal(HttpStatusCode.Forbidden, (await f.A.PostAsync(purge, Json.Body(new { path = p, commit = c2 }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.B.PostAsync(purge, Json.Body(new { path = p, commit = c1 }))).StatusCode);
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.NoContent, (await f.B.PostAsync(purge, Json.Body(new { path = p, commit = c2 }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.A.GetAsync($"/api/files/{id}/history")).StatusCode);
        var rebuilt = await f.Reindex();
        Assert.Null(rebuilt.Error);
        var after = await Json.Read(await f.A.GetAsync("/api/deleted"));
        Assert.DoesNotContain(after.EnumerateArray(), x => x.GetProperty("path").GetString() == p);
    }

    [Fact]
    public async Task Locks_are_mirrored_and_admins_can_break_them()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/LockTest/6147-27-IN-0301 Hub.SLDPRT";
        a.Cad(p, "6147-27-IN-0301");
        await a.CommitPush("Add hub");
        await f.Index();
        await a.Run("lfs", "lock", p);

        var locks = await Json.Read(await f.A.PostAsync("/api/locks/refresh", null));
        var l = locks.EnumerateArray().Single(x => x.GetProperty("path").GetString() == p);
        Assert.Equal(f.UserA, l.GetProperty("owner").GetString());
        Assert.Equal("6147-27-IN-0301", l.GetProperty("number").GetString());
        Assert.True(l.GetProperty("ageHours").GetDouble() >= 0);
        var id = l.GetProperty("id").GetString()!;

        var denied = await f.A.PostAsync($"/api/locks/{id}/break", Json.Body(new { reason = "test" }));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("Only admins", await denied.Content.ReadAsStringAsync());

        await Json.Read(await f.B.PostAsync($"/api/locks/{id}/break", Json.Body(new { reason = "Left at school" })));
        var gitea = f.App.Services.GetRequiredService<GiteaClient>();
        Assert.DoesNotContain(await gitea.ListLocks(f.Repo, CancellationToken.None), x => x.Id == id);
        var after = await Json.Read(await f.A.GetAsync("/api/locks"));
        Assert.DoesNotContain(after.EnumerateArray(), x => x.GetProperty("id").GetString() == id);
        var act = await Json.Read(await f.A.GetAsync("/api/activity?limit=20"));
        Assert.Contains(act.EnumerateArray(), x => x.GetProperty("type").GetString() == "lock.break" &&
            x.GetProperty("text").GetString()!.Contains("Left at school"));
    }

    private async Task<JsonElement> Check(object body, string secret = "hook-secret")
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/hooks/check") { Content = Json.Body(body) };
        req.Headers.Add("X-Pdm-Hook-Secret", secret);
        return await Json.Read(await f.Anon.SendAsync(req));
    }

    [Fact]
    public async Task Model_and_drawing_share_revisions_and_hook_protection()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        const string number = "6147-27-IN-0421";
        var model = $"{Folder}/Release Pair/{number} Side Plate.SLDPRT";
        var drawing = $"{Folder}/Release Pair/{number} Side Plate.sLDDRW";
        void Save(string modelRev, string drawingRev)
        {
            a.Cad(model, number, revision: modelRev);
            a.Cad(drawing, number, refs: [new { path = model }], revision: drawingRev);
        }
        Save("A", "B");
        await a.CommitPush("Save model and drawing with different letters");
        await f.Index();
        var modelId = await FileId(model);
        var drawingId = await FileId(drawing);
        Assert.Equal(drawing, (await Json.Read(await f.A.GetAsync($"/api/files/{modelId}/release-drawings")))[0].GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await f.A.PostAsync($"/api/files/{modelId}/release", Json.Body(new { comment = "First release" }))).StatusCode);
        Save("A", "A");
        var commitA = await a.CommitPush("Set both revisions to A");
        var releaseA = await Json.Read(await f.A.PostAsync($"/api/files/{modelId}/release", Json.Body(new { commit = commitA, comment = "First release" })));
        Assert.Equal(drawing, releaseA.GetProperty("drawingPaths")[0].GetString());
        Assert.Equal(releaseA.GetProperty("id").GetInt64(), (await Json.Read(await f.B.GetAsync($"/api/files/{drawingId}/releases")))[0].GetProperty("id").GetInt64());
        foreach (var path in new[] { model, drawing, VaultPaths.CadToMeta(drawing) })
            Assert.True((await Check(new { repo = f.Repo, pusher = f.UserB, paths = new[] { path } })).GetProperty("ok").GetBoolean());
        await Json.Read(await f.A.PostAsync($"/api/files/{drawingId}/revise", Json.Body(new { reason = "Fit it to the frame" })));
        var opt = new[] { "pdm-revise=" + number };
        Assert.False((await Check(new { repo = f.Repo, pusher = f.UserA, options = opt, paths = new[] { model } })).GetProperty("ok").GetBoolean());
        Assert.False((await Check(new { repo = f.Repo, pusher = f.UserB, options = opt, paths = new[] { model, drawing } })).GetProperty("ok").GetBoolean());
        Assert.True((await Check(new { repo = f.Repo, pusher = f.UserA, options = opt, paths = new[] { model, drawing } })).GetProperty("ok").GetBoolean());
        Save("B", "B");
        var commitB = await a.CommitPush("Set both revisions to B", opt);
        var releaseB = await Json.Read(await f.B.PostAsync($"/api/files/{modelId}/release", Json.Body(new { commit = commitB, comment = "Second release" })));
        Assert.Equal("B", releaseB.GetProperty("revision").GetString());
        var tags = await a.Run("ls-remote", "--tags", "origin");
        Assert.Contains($"{commitA}\trefs/tags/release/{number}/A^{{}}", tags);
        Assert.Contains($"{commitB}\trefs/tags/release/{number}/B^{{}}", tags);
        await f.App.Services.GetRequiredService<Indexer>().Run(f.Repo, true, CancellationToken.None);
        foreach (var path in new[] { model, drawing })
        {
            var file = await Json.Read(await f.A.GetAsync($"/api/files/{await FileId(path)}"));
            Assert.Equal("Released", file.GetProperty("file").GetProperty("state").GetString());
            Assert.Equal("B", file.GetProperty("file").GetProperty("revision").GetString());
        }
    }

    [Fact]
    public async Task Release_revise_and_the_hook_check()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/ReleaseTest/6147-27-IN-0401 Bracket.SLDPRT";
        a.Cad(p, "6147-27-IN-0401", configurations:
            [new { name = "Default", properties = new { Process = "Mill" } },
             new { name = "Bought", properties = new { Material = "6061-T6", Process = "COTS" } }]);
        await a.CommitPush("Add incomplete bracket");
        await f.Index();
        var id = await FileId(p);
        var incomplete = await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { comment = "Ready to cut" }));
        Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
        var errors = await incomplete.Content.ReadAsStringAsync();
        Assert.Contains("Material for configuration Default", errors);
        Assert.Contains("Vendor for configuration Bought", errors);
        Assert.Contains("Vendor PN for configuration Bought", errors);

        a.Cad(p, "6147-27-IN-0401");
        var c1 = await a.CommitPush("Complete bracket data card");
        await f.Index();

        Assert.Equal(HttpStatusCode.BadRequest, (await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { comment = "" }))).StatusCode);
        var rel = await Json.Read(await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { commit = c1, comment = "Ready to cut" })));
        Assert.Equal("A", rel.GetProperty("revision").GetString());
        Assert.Equal("release/6147-27-IN-0401/A", rel.GetProperty("tag").GetString());
        Assert.Equal(c1, rel.GetProperty("commit").GetString());
        Assert.Equal(64, rel.GetProperty("lfsOid").GetString()!.Length);
        var gitea = f.App.Services.GetRequiredService<GiteaClient>();
        Assert.True(await gitea.TagExists(f.Repo, "release/6147-27-IN-0401/A", CancellationToken.None));
        // Annotated tags show a second, peeled line that points at the commit.
        var tags = await a.Run("ls-remote", "--tags", "origin");
        Assert.Contains($"{c1}	refs/tags/release/6147-27-IN-0401/A^{{}}", tags);
        Assert.Equal(HttpStatusCode.Conflict, (await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { comment = "again" }))).StatusCode);

        // Released files stay open for work. The next release replaces this one.
        var r1 = await Check(new { repo = f.Repo, pusher = f.UserB, options = Array.Empty<string>(), paths = new[] { p, VaultPaths.CadToMeta(p) } });
        Assert.True(r1.GetProperty("ok").GetBoolean());
        using (var bad = new HttpRequestMessage(HttpMethod.Post, "/api/hooks/check")
               { Content = Json.Body(new { repo = f.Repo, pusher = "x", paths = new[] { p } }) })
        {
            bad.Headers.Add("X-Pdm-Hook-Secret", "wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.SendAsync(bad)).StatusCode);
        }
        using (var get = new HttpRequestMessage(HttpMethod.Get,
                   $"/api/hooks/check?repo={f.Repo}&pusher={f.UserA}&path={Uri.EscapeDataString(p)}&path=README.txt"))
        {
            get.Headers.Add("X-Pdm-Hook-Secret", "hook-secret");
            Assert.True((await Json.Read(await f.Anon.SendAsync(get))).GetProperty("ok").GetBoolean());
        }

        var revised = await Json.Read(await f.A.PostAsync($"/api/files/{id}/revise", Json.Body(new { reason = "Hole too small" })));
        Assert.Equal("Revising", revised.GetProperty("state").GetString());
        var opt = "pdm-revise=6147-27-IN-0401";
        Assert.False((await Check(new { repo = f.Repo, pusher = f.UserB, options = new[] { opt }, paths = new[] { p } })).GetProperty("ok").GetBoolean());
        Assert.False((await Check(new { repo = f.Repo, pusher = f.UserA, options = Array.Empty<string>(), paths = new[] { p } })).GetProperty("ok").GetBoolean());
        Assert.True((await Check(new { repo = f.Repo, pusher = f.UserA, options = new[] { opt }, paths = new[] { p } })).GetProperty("ok").GetBoolean());
        Assert.True((await Check(new { repo = "some-other-repo", pusher = f.UserB, paths = new[] { p } })).GetProperty("ok").GetBoolean());

        a.Cad(p, "6147-27-IN-0401", revision: "B");
        var c2 = await a.CommitPush("Bigger hole", opt);
        await f.Index();
        var file = await Json.Read(await f.A.GetAsync($"/api/files/{id}"));
        Assert.Equal("WorkInProgress", file.GetProperty("file").GetProperty("state").GetString());

        var relB = await Json.Read(await f.B.PostAsync($"/api/files/{id}/release", Json.Body(new { comment = "Fixed hole" })));
        Assert.Equal("B", relB.GetProperty("revision").GetString());
        Assert.Equal(c2, relB.GetProperty("commit").GetString());
        var rels = await Json.Read(await f.A.GetAsync($"/api/files/{id}/releases"));
        Assert.Equal("Hole too small", rels[1].GetProperty("revisedReason").GetString());

        // Shop files for the release.
        var relId = relB.GetProperty("id").GetInt64();
        var pdf = Encoding.UTF8.GetBytes("%PDF-1.4 test");
        Assert.Equal(HttpStatusCode.OK, (await f.A.PutAsync($"/api/releases/{relId}/done/Bracket.pdf", new ByteArrayContent(pdf))).StatusCode);
        Assert.Equal(pdf, await f.A.GetByteArrayAsync($"/api/releases/{relId}/done/Bracket.pdf"));
        Assert.Equal(HttpStatusCode.BadRequest, (await f.A.PutAsync($"/api/releases/{relId}/done/run.exe", new ByteArrayContent(pdf))).StatusCode);
        var big = new byte[3 * 1024 * 1024];
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await f.A.PutAsync($"/api/releases/{relId}/done/big.stl", new ByteArrayContent(big))).StatusCode);
        var withShop = await Json.Read(await f.A.GetAsync($"/api/releases/{relId}"));
        Assert.Equal("Bracket.pdf", withShop.GetProperty("shopFiles").EnumerateArray().Single().GetProperty("name").GetString());
    }

    [Fact]
    public async Task Released_files_stay_open_and_the_next_release_replaces_it()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        using var b = await Clone.Make(f.UserB, PassB);
        const string number = "6147-27-IN-0431";
        var p = Folder + "/KeepWorking/" + number + " Spacer.SLDPRT";
        a.Cad(p, number, revision: "A");
        var c1 = await a.CommitPush("Prototype spacer");
        await f.Index();
        var id = await FileId(p);
        var relA = await Json.Read(await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { commit = c1, comment = "Prototype" })));
        Assert.Equal("A", relA.GetProperty("revision").GetString());

        // Someone else keeps working on it without a revise.
        await b.Run("pull", "-q", "--rebase", "origin", TestEnv.Need("BRANCH"));
        b.Cad(p, number, revision: "B");
        var c2 = await b.CommitPush("Thinner spacer");
        await f.Index();
        var working = await Json.Read(await f.A.GetAsync($"/api/files/{id}"));
        Assert.Equal("Released", working.GetProperty("file").GetProperty("state").GetString());
        Assert.Equal("A", working.GetProperty("file").GetProperty("revision").GetString());
        Assert.Contains((await Json.Read(await f.A.GetAsync("/api/done"))).EnumerateArray()
            .SelectMany(g => g.GetProperty("items").EnumerateArray()), i => i.GetProperty("number").GetString() == number &&
            i.GetProperty("revision").GetString() == "A");

        var relB = await Json.Read(await f.B.PostAsync($"/api/files/{id}/release", Json.Body(new { commit = c2, comment = "Final" })));
        Assert.Equal("B", relB.GetProperty("revision").GetString());
        var rels = await Json.Read(await f.A.GetAsync($"/api/files/{id}/releases"));
        Assert.Equal("Replaced by rev B", rels[1].GetProperty("revisedReason").GetString());
        Assert.Equal(JsonValueKind.Null, rels[0].GetProperty("revisedAt").ValueKind);
        var items = (await Json.Read(await f.A.GetAsync("/api/done"))).EnumerateArray()
            .SelectMany(g => g.GetProperty("items").EnumerateArray()).Where(i => i.GetProperty("number").GetString() == number).ToList();
        Assert.Equal("B", Assert.Single(items).GetProperty("revision").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { commit = c2, comment = "Same again" }))).StatusCode);

        await f.App.Services.GetRequiredService<Indexer>().Run(f.Repo, true, CancellationToken.None);
        var rebuilt = await Json.Read(await f.A.GetAsync($"/api/files/{await FileId(p)}"));
        Assert.Equal("Released", rebuilt.GetProperty("file").GetProperty("state").GetString());
        Assert.Equal("B", rebuilt.GetProperty("file").GetProperty("revision").GetString());

        // A deleted and restored model still lists its earlier releases.
        await a.Run("pull", "-q", "--rebase", "origin", TestEnv.Need("BRANCH"));
        await a.Run("rm", "-q", "--", p, VaultPaths.CadToMeta(p));
        await a.CommitPush("Delete spacer");
        await f.Index();
        a.Cad(p, number, revision: "B");
        await a.CommitPush("Restore spacer");
        await f.Index();
        var restored = await Json.Read(await f.A.GetAsync($"/api/files/{await FileId(p)}/releases"));
        Assert.Equal(["B", "A"], restored.EnumerateArray().Select(r => r.GetProperty("revision").GetString()).ToArray());
    }

    [Fact]
    public async Task Previews_are_stored_by_lfs_oid_with_a_size_limit()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/PreviewTest/6147-27-IN-0501 Gear.SLDPRT";
        a.Cad(p, "6147-27-IN-0501");
        await a.CommitPush("Add gear");
        await f.Index();
        var d = await Json.Read(await f.A.GetAsync($"/api/files/{await FileId(p)}"));
        var oid = d.GetProperty("latest").GetProperty("lfsOid").GetString()!;
        var png = RandomNumberGenerator.GetBytes(5000);
        var up = await Json.Read(await f.A.PutAsync($"/api/blobs/{oid}/preview.png", new ByteArrayContent(png)));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(png)), up.GetProperty("sha256").GetString());
        Assert.Equal(png, await f.A.GetByteArrayAsync($"/api/blobs/{oid}/preview.png"));
        var again = await Json.Read(await f.A.GetAsync($"/api/files/{await FileId(p)}"));
        Assert.Contains(again.GetProperty("previews").EnumerateArray(), x => x.GetString() == "preview.png");

        Assert.Equal(HttpStatusCode.NotFound, (await f.A.PutAsync($"/api/blobs/{new string('0', 64)}/preview.png", new ByteArrayContent(png))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await f.A.PutAsync($"/api/blobs/{oid}/other.png", new ByteArrayContent(png))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await f.A.PutAsync($"/api/blobs/{oid}/preview.glb", new ByteArrayContent(new byte[2 * 1024 * 1024]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.GetAsync($"/api/blobs/{oid}/preview.png")).StatusCode);
    }

    [Fact]
    public async Task Live_events_and_the_webhook()
    {
        Need();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/events");
        using var res = await f.A.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token));
        Assert.Equal("event: hello", await reader.ReadLineAsync(cts.Token));

        // Webhook: bad signature is refused, a good one is accepted.
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            @ref = "refs/heads/" + TestEnv.Need("BRANCH"), repository = new { name = f.Repo },
        }));
        using (var bad = new HttpRequestMessage(HttpMethod.Post, "/api/hooks/gitea") { Content = new ByteArrayContent(body) })
        {
            bad.Headers.Add("X-Gitea-Signature", "00");
            bad.Headers.Add("X-Gitea-Event", "push");
            Assert.Equal(HttpStatusCode.Unauthorized, (await f.Anon.SendAsync(bad)).StatusCode);
        }
        using (var good = new HttpRequestMessage(HttpMethod.Post, "/api/hooks/gitea") { Content = new ByteArrayContent(body) })
        {
            good.Headers.Add("X-Gitea-Signature",
                Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("webhook-secret"), body)));
            good.Headers.Add("X-Gitea-Event", "push");
            Assert.Equal(HttpStatusCode.Accepted, (await f.Anon.SendAsync(good)).StatusCode);
        }
        Assert.True(f.App.Services.GetRequiredService<IndexQueue>().Reader.TryRead(out var queued));
        Assert.Equal(f.Repo, queued);

        using var a = await Clone.Make(f.UserA, PassA);
        a.Cad(Folder + "/EventTest/6147-27-IN-0601 Shaft.SLDPRT", "6147-27-IN-0601");
        var sha = await a.CommitPush("Add shaft");
        await f.Index();

        string? line;
        var sawPush = false;
        while ((line = await reader.ReadLineAsync(cts.Token)) != null)
        {
            if (line == "event: push") sawPush = true;
            if (sawPush && line.StartsWith("data:"))
            {
                Assert.Contains(sha, line);
                break;
            }
        }
        Assert.True(sawPush);
    }

    [Fact]
    public async Task Rebuild_from_scratch_gives_the_same_index()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/RebuildTest/6147-27-IN-0701 Tube.SLDPRT";
        a.Cad(p, "6147-27-IN-0701");
        await a.CommitPush("Add tube");
        await f.Index();
        var id = await FileId(p);
        await Json.Read(await f.A.PostAsync($"/api/files/{id}/release", Json.Body(new { comment = "Go" })));
        var before = await f.Db(db => db.Files.CountAsync(x => !x.Deleted));
        var versions = await f.Db(db => db.Versions.CountAsync());

        var r = await f.App.Services.GetRequiredService<Indexer>().Run(f.Repo, true, CancellationToken.None);
        Assert.Null(r.Error);
        Assert.True(r.Reset);
        Assert.Equal(before, await f.Db(db => db.Files.CountAsync(x => !x.Deleted)));
        Assert.Equal(versions, await f.Db(db => db.Versions.CountAsync()));
        var file = await Json.Read(await f.A.GetAsync($"/api/files/{await FileId(p)}"));
        Assert.Equal("Released", file.GetProperty("file").GetProperty("state").GetString());
        Assert.Equal("A", file.GetProperty("file").GetProperty("revision").GetString());
        Assert.Single(file.GetProperty("releases").EnumerateArray());
    }
}

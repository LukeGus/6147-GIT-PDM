using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Pdm.Portal.Indexing;

namespace Pdm.Portal.Tests.Integration;

// Working from the website: check out, upload, check in, and the file actions, against the real Gitea.
[Collection("portal")]
[Trait("Category", "Integration")]
public class WebWorkFlowTests(PortalFixture f)
{
    private const string Folder = "2027/Robot/Intake";
    private static string PassA => TestEnv.Need("PASS_A");
    private static void Need() => Assert.SkipUnless(TestEnv.Available, TestEnv.SkipReason);

    private async Task<long> FileId(string path)
    {
        var e = await Json.Read(await f.A.GetAsync($"/api/files/by-path?path={Uri.EscapeDataString(path)}"));
        return e.GetProperty("file").GetProperty("id").GetInt64();
    }

    private static byte[] Bytes(int n = 4096) => Random.Shared.GetItems<byte>(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(), n);

    private static async Task<JsonElement> Upload(HttpClient c, params (string Name, byte[] Data)[] files)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (name, data) in files)
        {
            var part = new ByteArrayContent(data);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "files", name);
        }
        return await Json.Read(await c.PostAsync("/api/checkin/upload", form));
    }

    private async Task<byte[]> Download(long id) => await f.A.GetByteArrayAsync($"/api/files/{id}/download");

    private async Task<bool> LockedBy(string path, string who)
    {
        var locks = await Json.Read(await f.A.PostAsync("/api/locks/refresh", null));
        return locks.EnumerateArray().Any(l => l.GetProperty("path").GetString() == path && l.GetProperty("owner").GetString() == who);
    }

    [Fact]
    public async Task Check_out_upload_and_check_in_from_the_website()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/WebTest/6147-27-IN-0901 Web Plate.SLDPRT";
        a.Cad(p, "6147-27-IN-0901");
        await a.CommitPush("Add web plate");
        await f.Index();
        var id = await FileId(p);
        var first = await Download(id);

        // Check in needs a check out first.
        var name = VaultPaths.FileName(p);
        var early = await Upload(f.A, (name, Bytes()));
        Assert.Equal("blocked", early.GetProperty("files")[0].GetProperty("role").GetString());

        var co = await Json.Read(await f.A.PostAsync($"/api/files/{id}/checkout", Json.Body(new { note = "Thicker plate" })));
        Assert.False(string.IsNullOrEmpty(co.GetProperty("lockId").GetString()));
        Assert.True(await LockedBy(p, f.UserA));
        var locks = await Json.Read(await f.A.GetAsync("/api/locks"));
        var mine = locks.EnumerateArray().Single(l => l.GetProperty("path").GetString() == p);
        Assert.Equal("Thicker plate", mine.GetProperty("note").GetString());
        Assert.Equal("web", mine.GetProperty("source").GetString());

        // Someone else cannot take it.
        var taken = await f.B.PostAsync($"/api/files/{id}/checkout", Json.Body(new { }));
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);

        // The same bytes as downloaded are caught.
        var same = await Upload(f.A, (name, first));
        Assert.Contains(same.GetProperty("files")[0].GetProperty("checks").EnumerateArray(),
            c => !c.GetProperty("ok").GetBoolean() && c.GetProperty("text").GetString()!.Contains("press Save"));

        var changed = Bytes(5000);
        // A second browser download is saved as "Name (1).SLDPRT". It still matches the vault file.
        var up = await Upload(f.A, (Path.GetFileNameWithoutExtension(name) + " (1)" + Path.GetExtension(name), changed));
        var item = up.GetProperty("files")[0];
        Assert.Equal(name, item.GetProperty("name").GetString());
        Assert.Equal("update", item.GetProperty("role").GetString());
        Assert.Equal(id, item.GetProperty("fileId").GetInt64());
        Assert.All(item.GetProperty("checks").EnumerateArray(), c => Assert.True(c.GetProperty("ok").GetBoolean()));

        var noComment = await f.A.PostAsync("/api/checkin", Json.Body(new
        {
            uploadId = up.GetProperty("uploadId").GetString(), comment = "", keepCheckedOut = false,
            items = new[] { new { name, fileId = id } },
        }));
        Assert.Equal(HttpStatusCode.BadRequest, noComment.StatusCode);

        var result = await Json.Read(await f.A.PostAsync("/api/checkin", Json.Body(new
        {
            uploadId = up.GetProperty("uploadId").GetString(), comment = "Thicker plate from the website", keepCheckedOut = false,
            items = new[] { new { name, fileId = (long?)id, folder = (string?)null, card = new { properties = new Dictionary<string, string> { ["Name"] = "Thick Web Plate" } } } },
        })));
        Assert.Equal(40, result.GetProperty("commit").GetString()!.Length);
        Assert.Equal(changed, await Download(id));
        Assert.False(await LockedBy(p, f.UserA));

        var detail = await Json.Read(await f.A.GetAsync($"/api/files/{id}"));
        Assert.Equal("Thick Web Plate", detail.GetProperty("properties").GetProperty("Name").GetString());
        Assert.Equal("Thicker plate from the website", detail.GetProperty("latest").GetProperty("comment").GetString()!.Split('\n')[0]);
        Assert.Null(detail.GetProperty("latest").GetProperty("metaError").GetString());

        // The commit is the student's own and the clone sees it.
        await a.Run("pull", "-q", "--rebase", "origin", TestEnv.Need("BRANCH"));
        var log = await a.Run("log", "-1", "--format=%ae%n%B");
        Assert.StartsWith(f.UserA + "@", log);
        Assert.Contains("Pdm-Source: web", log);
    }

    [Fact]
    public async Task New_files_rollback_copy_move_and_restore()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var number = (await Json.Read(await f.A.PostAsync("/api/numbers", Json.Body(new { subsystem = "IN", kind = "part", description = "Web Spacer" }))))
            .GetProperty("number").GetString()!;
        var name = number + " Web Spacer.SLDPRT";
        var v1 = Bytes(3000);
        var up = await Upload(f.A, (name, v1));
        var staged = up.GetProperty("files")[0];
        Assert.Equal("new", staged.GetProperty("role").GetString());
        Assert.Equal(Folder, staged.GetProperty("folder").GetString());

        // B cannot use A's number.
        var stolen = await Upload(f.B, (name, v1));
        Assert.Contains(stolen.GetProperty("files")[0].GetProperty("checks").EnumerateArray(),
            c => !c.GetProperty("ok").GetBoolean() && c.GetProperty("text").GetString()!.Contains("was given to"));

        var made = await Json.Read(await f.A.PostAsync("/api/checkin", Json.Body(new
        {
            uploadId = up.GetProperty("uploadId").GetString(), comment = "New spacer", keepCheckedOut = false,
            items = new[] { new { name, fileId = (long?)null, folder = Folder + "/WebTest" } },
        })));
        var id = made.GetProperty("files")[0].GetProperty("fileId").GetInt64();
        var path = Folder + "/WebTest/" + name;
        Assert.Equal(path, made.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal(v1, await Download(id));

        // Second version, then roll back to the first.
        await Json.Read(await f.A.PostAsync($"/api/files/{id}/checkout", Json.Body(new { })));
        var v2 = Bytes(3100);
        var up2 = await Upload(f.A, (name, v2));
        await Json.Read(await f.A.PostAsync("/api/checkin", Json.Body(new
        {
            uploadId = up2.GetProperty("uploadId").GetString(), comment = "Second spacer", keepCheckedOut = true,
            items = new[] { new { name, fileId = (long?)id } },
        })));
        Assert.True(await LockedBy(path, f.UserA));
        var history = await Json.Read(await f.A.GetAsync($"/api/files/{id}/history"));
        var oldest = history.EnumerateArray().Last().GetProperty("id").GetInt64();
        await Json.Read(await f.A.PostAsync($"/api/files/{id}/rollback", Json.Body(new { versionId = oldest, keepCheckedOut = true })));
        Assert.Equal(v1, await Download(id));

        // Move keeps the file and its history.
        var moved = await Json.Read(await f.A.PostAsync($"/api/files/{id}/move", Json.Body(new { folder = Folder, description = "Web Spacer Moved" })));
        var newPath = moved.GetProperty("files")[0].GetProperty("path").GetString()!;
        Assert.Equal($"{Folder}/{number} Web Spacer Moved.SLDPRT", newPath);
        Assert.Equal(id, await FileId(newPath));
        Assert.False(await LockedBy(path, f.UserA));

        // Copy gets a new number and the same bytes.
        var copy = await Json.Read(await f.A.PostAsync($"/api/files/{id}/copy", Json.Body(new { description = "Web Spacer Copy" })));
        var copyId = copy.GetProperty("files")[0].GetProperty("fileId").GetInt64();
        var copyFile = await Json.Read(await f.A.GetAsync($"/api/files/{copyId}"));
        Assert.NotEqual(number, copyFile.GetProperty("file").GetProperty("number").GetString());
        Assert.Equal(v1, await Download(copyId));

        // Delete, then restore from the website.
        var latest = (await Json.Read(await f.A.GetAsync($"/api/files/{copyId}"))).GetProperty("latest").GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NoContent, (await f.A.DeleteAsync($"/api/files/{copyId}?versionId={latest}")).StatusCode);
        var restored = await Json.Read(await f.A.PostAsync($"/api/deleted/{copyId}/restore", Json.Body(new { })));
        var back = restored.GetProperty("files")[0].GetProperty("fileId").GetInt64();
        Assert.Equal(v1, await Download(back));
    }

    [Fact]
    public async Task A_new_part_without_a_number_gets_one_and_the_card_changes_without_a_check_out()
    {
        Need();
        var up = await Upload(f.A, ("Motor Mount.SLDPRT", Bytes(3500)));
        var staged = up.GetProperty("files")[0];
        Assert.Equal("new", staged.GetProperty("role").GetString());
        Assert.All(staged.GetProperty("checks").EnumerateArray(), c => Assert.True(c.GetProperty("ok").GetBoolean()));
        var made = await Json.Read(await f.A.PostAsync("/api/checkin", Json.Body(new
        {
            uploadId = up.GetProperty("uploadId").GetString(), comment = "New motor mount", keepCheckedOut = false,
            items = new[] { new { name = "Motor Mount.SLDPRT", fileId = (long?)null, folder = (string?)null, subsystem = "IN", newName = "Motor Mount" } },
        })));
        var file = made.GetProperty("files")[0];
        var path = file.GetProperty("path").GetString()!;
        Assert.Matches(@"^2027/Robot/Intake/6147-27-IN-\d{4} Motor Mount\.SLDPRT$", path);
        var id = file.GetProperty("fileId").GetInt64();

        var saved = await Json.Read(await f.A.PostAsync($"/api/files/{id}/card", Json.Body(new
        {
            card = new { properties = new Dictionary<string, string> { ["Name"] = "Motor Mount Plate" },
                configurations = new[] { new { name = "Default", properties = new Dictionary<string, string> { ["Process"] = "Machined" } } } },
        })));
        Assert.Equal(40, saved.GetProperty("commit").GetString()!.Length);
        var detail = await Json.Read(await f.A.GetAsync($"/api/files/{id}"));
        Assert.Equal("Motor Mount Plate", detail.GetProperty("properties").GetProperty("Name").GetString());
        Assert.False(await LockedBy(path, f.UserA));

        // Not while someone else has it.
        await Json.Read(await f.A.PostAsync($"/api/files/{id}/checkout", Json.Body(new { })));
        var blocked = await f.B.PostAsync($"/api/files/{id}/card", Json.Body(new { card = new { properties = new Dictionary<string, string> { ["Name"] = "Nope" } } }));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await f.A.DeleteAsync($"/api/files/{id}/checkout")).StatusCode);
    }

    [Fact]
    public async Task Assembly_download_has_its_parts_in_vault_folders()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var part = Folder + "/WebZip/6147-27-IN-0911 Zip Part.SLDPRT";
        var asm = Folder + "/WebZip/6147-27-IN-0900 Zip Assembly.SLDASM";
        a.Cad(part, "6147-27-IN-0911");
        a.Cad(asm, "6147-27-IN-0900", refs: [new { path = part, quantity = 2 }]);
        await a.CommitPush("Add zip assembly");
        await f.Index();
        var bytes = await f.A.GetByteArrayAsync($"/api/files/{await FileId(asm)}/download-set");
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains(asm, names);
        Assert.Contains(part, names);
        Assert.Contains("How to open these files.txt", names);
    }

    [Fact]
    public async Task Release_from_the_website_with_uploaded_exports()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/WebRelease/6147-27-IN-0921 Print Clip.SLDPRT";
        a.Cad(p, "6147-27-IN-0921", configurations: [new { name = "Default", properties = new { Material = "PLA", Process = "3D print" } }]);
        await a.CommitPush("Add print clip");
        await f.Index();
        var id = await FileId(p);

        var plan = await Json.Read(await f.A.GetAsync($"/api/files/{id}/release-plan"));
        Assert.Empty(plan.GetProperty("problems").EnumerateArray());
        var exports = plan.GetProperty("exports").EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToList();
        Assert.Contains("6147-27-IN-0921 A Default.step", exports);
        Assert.Contains("6147-27-IN-0921 A Default.stl", exports);

        var made = await Json.Read(await f.A.PostAsync($"/api/files/{id}/web-release", Json.Body(new { comment = "Print it" })));
        var rel = made.GetProperty("release");
        Assert.Equal("A", rel.GetProperty("revision").GetString());
        Assert.Equal(JsonValueKind.Null, rel.GetProperty("packageStatus").ValueKind);
        var rid = rel.GetProperty("id").GetInt64();
        var detail = await Json.Read(await f.A.GetAsync($"/api/files/{id}"));
        Assert.Equal("A", detail.GetProperty("properties").GetProperty("Revision").GetString());

        // A wrong file is refused, the right ones finish the package.
        var bad = await f.A.PutAsync($"/api/releases/{rid}/done/{Uri.EscapeDataString("6147-27-IN-0921 A Default.step")}", new ByteArrayContent("not a step"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var hashes = new Dictionary<string, string>();
        foreach (var (n, body) in new[] { ("6147-27-IN-0921 A Default.step", "ISO-10303-21;\nHEADER;"u8.ToArray()), ("6147-27-IN-0921 A Default.stl", "solid clip\nendsolid"u8.ToArray()) })
        {
            var r = await Json.Read(await f.A.PutAsync($"/api/releases/{rid}/done/{Uri.EscapeDataString(n)}", new ByteArrayContent(body)));
            hashes[n] = r.GetProperty("sha256").GetString()!;
        }
        var left = await Json.Read(await f.A.GetAsync($"/api/releases/{rid}/exports"));
        Assert.Equal(2, left.GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await f.A.PostAsync($"/api/releases/{rid}/done/complete", Json.Body(new { files = hashes }))).StatusCode);
        var after = await Json.Read(await f.A.GetAsync($"/api/releases/{rid}"));
        Assert.Equal("Ready", after.GetProperty("packageStatus").GetString());
    }

    [Fact]
    public async Task Asking_to_check_in_sends_a_message()
    {
        Need();
        using var a = await Clone.Make(f.UserA, PassA);
        var p = Folder + "/WebAsk/6147-27-IN-0931 Ask Plate.SLDPRT";
        a.Cad(p, "6147-27-IN-0931");
        await a.CommitPush("Add ask plate");
        await f.Index();
        var id = await FileId(p);
        Assert.Equal(HttpStatusCode.Conflict, (await f.B.PostAsync($"/api/files/{id}/ask", Json.Body(new { }))).StatusCode);
        await Json.Read(await f.A.PostAsync($"/api/files/{id}/checkout", Json.Body(new { })));
        Assert.Equal(HttpStatusCode.NoContent, (await f.B.PostAsync($"/api/files/{id}/ask", Json.Body(new { message = "Need it for the arm" }))).StatusCode);
        var inbox = await Json.Read(await f.A.GetAsync("/api/notifications"));
        Assert.Contains(inbox.EnumerateArray(), n => n.GetProperty("type").GetString() == "ask" && n.GetProperty("text").GetString()!.Contains("Need it for the arm"));
        Assert.Equal(HttpStatusCode.NoContent, (await f.A.DeleteAsync($"/api/files/{id}/checkout")).StatusCode);
        Assert.False(await LockedBy(p, f.UserA));
        var after = await Json.Read(await f.A.GetAsync("/api/notifications"));
        Assert.All(after.EnumerateArray().Where(n => n.GetProperty("fileId").ValueKind == JsonValueKind.Number && n.GetProperty("fileId").GetInt64() == id),
            n => Assert.True(n.GetProperty("read").GetBoolean()));
    }
}

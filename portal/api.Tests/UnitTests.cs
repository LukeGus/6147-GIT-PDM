using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pdm.Portal.Endpoints;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;
using Pdm.Portal.Storage;
using Pdm.Portal.Data;
using Pdm.Portal.Queries;

namespace Pdm.Portal.Tests;

public class AddinVersionTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("0.9.0", false)]
    [InlineData("0.9.1", true)]
    [InlineData("0.10.0", true)]
    [InlineData("0.9.01", false)]
    [InlineData("0.9.1.0", false)]
    [InlineData("garbage", false)]
    public void MinimumUsesThreeNumericComponents(string? version, bool allowed)
    {
        var options = new PortalOptions { AddinMinVersion = "0.9.1" };
        Assert.Equal(allowed, options.CheckAddinVersion(version) == null);
    }

    [Fact]
    public void ZeroMinimumAllowsOlderClients()
    {
        Assert.Null(new PortalOptions().CheckAddinVersion(null));
    }
}

public class RevisionTests
{
    private static readonly string[] Skip = ["I", "O", "Q", "S", "X", "Z"];

    [Theory]
    [InlineData(null, "A")]
    [InlineData("A", "B")]
    [InlineData("H", "J")]
    [InlineData("N", "P")]
    [InlineData("R", "T")]
    [InlineData("W", "Y")]
    [InlineData("Y", "AA")]
    [InlineData("AA", "AB")]
    [InlineData("AY", "BA")]
    [InlineData("YY", "AAA")]
    public void Next_skips_letters_and_rolls_over(string? current, string expected) =>
        Assert.Equal(expected, Revisions.Next(current, "A", Skip));

    [Fact]
    public void Twenty_letters_before_AA()
    {
        string? r = null;
        var seen = new List<string>();
        for (var i = 0; i < 21; i++) seen.Add(r = Revisions.Next(r, "A", Skip));
        Assert.Equal("ABCDEFGHJKLMNPRTUVWY", string.Concat(seen.Take(20)));
        Assert.Equal("AA", seen[20]);
    }
}

public class NumberTests
{
    private static readonly VaultSettings S = VaultSettings.Default(6147, 2027);

    [Fact]
    public void Format_and_parse()
    {
        Assert.Equal("6147-27-DT-0104", S.FormatNumber("DT", 104));
        var p = NumberService.Parse(S, "6147-27-DT-0104");
        Assert.Equal((2027, "DT", 104), p);
        Assert.Null(NumberService.Parse(S, "6147-27-DT-104"));
        Assert.Null(NumberService.Parse(S, "Bracket"));
    }

    [Fact]
    public void Assembly_takes_next_free_hundred()
    {
        Assert.Equal(100, NumberService.Pick("assembly", 100, new HashSet<int>()));
        Assert.Equal(200, NumberService.Pick("assembly", 100, new HashSet<int> { 100, 101, 102 }));
        Assert.Equal(100, NumberService.Pick("assembly", 100, new HashSet<int> { 200 }));
    }

    [Fact]
    public void Part_fills_in_after_newest_assembly()
    {
        Assert.Equal(1, NumberService.Pick("part", 100, new HashSet<int>()));
        Assert.Equal(101, NumberService.Pick("part", 100, new HashSet<int> { 100 }));
        Assert.Equal(103, NumberService.Pick("part", 100, new HashSet<int> { 100, 101, 102 }));
        Assert.Equal(201, NumberService.Pick("part", 100, new HashSet<int> { 100, 101, 200 }));
        // Never a multiple of 100.
        Assert.Equal(201, NumberService.Pick("part", 100, new HashSet<int> { 100, 101 }.Concat(Enumerable.Range(102, 98)).ToHashSet()));
    }

    [Fact]
    public void Part_wraps_to_free_low_numbers_when_full()
    {
        var taken = Enumerable.Range(9900, 100).ToHashSet();
        Assert.Equal(1, NumberService.Pick("part", 100, taken));
    }
}

public class GitParsingTests
{
    [Fact]
    public void Name_status_with_rename()
    {
        var z = "M\0a b.txt\0R100\0old/x.SLDPRT\0new/x.SLDPRT\0D\0gone.SLDPRT\0A\0.pdm/meta/n.SLDPRT.json\0";
        var c = Git.ParseChanges(z);
        Assert.Equal(4, c.Count);
        Assert.Equal(new Change('M', "a b.txt", null), c[0]);
        Assert.Equal(new Change('R', "new/x.SLDPRT", "old/x.SLDPRT"), c[1]);
        Assert.Equal('D', c[2].Status);
        Assert.Equal(".pdm/meta/n.SLDPRT.json", c[3].Path);
    }

    [Fact]
    public void Lfs_pointer()
    {
        var oid = new string('a', 64);
        var p = LfsPointer.Parse(Encoding.UTF8.GetBytes($"version https://git-lfs.github.com/spec/v1\noid sha256:{oid}\nsize 1234\n"));
        Assert.Equal((oid, 1234L), p);
        Assert.Null(LfsPointer.Parse(Encoding.UTF8.GetBytes("hello")));
    }
}

public class VaultPathTests
{
    [Fact]
    public void Meta_and_cad_paths()
    {
        const string cad = "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT";
        var meta = VaultPaths.CadToMeta(cad);
        Assert.Equal(".pdm/meta/" + cad + ".json", meta);
        Assert.True(VaultPaths.IsMeta(meta));
        Assert.Equal(cad, VaultPaths.ToCad(meta));
        Assert.Equal(cad, VaultPaths.ToCad(cad));
        Assert.Equal("part", VaultPaths.KindFromPath(cad));
        Assert.Equal("assembly", VaultPaths.KindFromPath("x.sldasm"));
        Assert.Equal("other", VaultPaths.KindFromPath("x.step"));
        Assert.Equal("Bracket", VaultPaths.DescriptionFromName(cad, "6147-27-DT-0104"));
    }

    [Fact]
    public void Search_words()
    {
        var t = VaultPaths.SearchText("6147-27-DT-0104", "a/Bracket.SLDPRT", ["6061-T6"]);
        Assert.Contains("614727dt0104", t);
        Assert.Contains("bracket", t);
        Assert.Equal("6147:* & 27:* & dt:*", VaultPaths.TsQuery("6147-27-DT"));
        Assert.Null(VaultPaths.TsQuery(" -- "));
    }
}

public class SignatureTests
{
    [Fact]
    public void Webhook_signature_is_hex_hmac_sha256()
    {
        var body = Encoding.UTF8.GetBytes("{\"ref\":\"refs/heads/main\"}");
        var sig = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("s3cret"), body));
        Assert.True(Api.ValidSignature("s3cret", body, sig));
        Assert.False(Api.ValidSignature("other", body, sig));
        Assert.False(Api.ValidSignature("s3cret", body, ""));
        Assert.False(Api.ValidSignature("", body, sig));
    }

    [Fact]
    public void Shop_names()
    {
        Assert.True(FileStore.IsShopName("6147-27-DT-0104 Bracket.pdf"));
        Assert.True(FileStore.IsShopName("plate.DXF"));
        Assert.False(FileStore.IsShopName("../x.pdf"));
        Assert.False(FileStore.IsShopName("x.exe"));
        Assert.True(FileStore.IsOid(new string('0', 64)));
        Assert.False(FileStore.IsOid("../../etc"));
    }
}

// Checks the meta schema from vault-seed with the good and bad examples there.
public class MetaSchemaTests
{
    private static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "vault-seed"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
        }
    }

    private static Json.Schema.JsonSchema Schema()
    {
        var path = Path.Combine(Root, "vault-seed", "content", ".pdm", "schema", "meta.schema.json");
        var bytes = File.ReadAllBytes(path);
        return new MetaValidator().Schema(Convert.ToHexString(SHA256.HashData(bytes)), bytes)!;
    }

    public static TheoryData<string> Good() => new(Directory.GetFiles(Path.Combine(Root, "vault-seed", "tests", "meta-good")));
    public static TheoryData<string> Bad() => new(Directory.GetFiles(Path.Combine(Root, "vault-seed", "tests", "meta-bad")));

    [Theory]
    [MemberData(nameof(Good))]
    public void Good_examples_pass(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        var path = doc.RootElement.GetProperty("path").GetString()!;
        Assert.Null(MetaValidator.Check(Schema(), doc.RootElement, path));
    }

    [Theory]
    [MemberData(nameof(Bad))]
    public void Bad_examples_fail(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        var path = doc.RootElement.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "x.SLDPRT";
        Assert.NotNull(MetaValidator.Check(Schema(), doc.RootElement, path));
    }

    [Fact]
    public void Path_must_match_where_the_meta_sits()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root, "vault-seed", "tests", "meta-good", "part.json")));
        Assert.NotNull(MetaValidator.Check(Schema(), doc.RootElement, "somewhere/else.SLDPRT"));
    }
}

public class WebApiTests
{
    [Fact]
    public void Temp_passwords_are_two_words_and_two_digits()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var p = Pdm.Portal.Admin.TempPassword.Make();
            Assert.True(Pdm.Portal.Admin.TempPassword.LooksRight(p));
            Assert.True(p.Length >= 8, "Gitea needs 8 characters: " + p);
            seen.Add(p);
        }
        Assert.True(seen.Count > 190);
    }

    [Theory]
    [InlineData("addin/1.2.3", "addin", "1.2.3")]
    [InlineData("addin/0.1.0-beta+5", "addin", "0.1.0-beta+5")]
    [InlineData("cli/2026.11.22", "cli", "2026.11.22")]
    public void Client_header_is_read(string header, string client, string version)
    {
        var c = ClientSeenMiddleware.Parse(header);
        Assert.Equal((client, version), c);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0)")]
    [InlineData("addin")]
    [InlineData("addin/1 2")]
    public void Bad_client_headers_are_ignored(string? header) => Assert.Null(ClientSeenMiddleware.Parse(header));

    [Fact]
    public void Old_versions_get_the_commit_in_the_download_name()
    {
        Assert.Equal("6147-27-DT-0104 Bracket.SLDPRT", WebApi.DownloadName("6147-27-DT-0104 Bracket.SLDPRT", null));
        Assert.Equal("6147-27-DT-0104 Bracket (abcdef1).SLDPRT",
            WebApi.DownloadName("6147-27-DT-0104 Bracket.SLDPRT", "abcdef1234567890"));
    }

    [Fact]
    public void Settings_changes_are_described_in_plain_words()
    {
        var old = VaultSettings.Default(6147, 2027) with
        {
            Subsystems = [new("DT", "Drivetrain", "2027/Robot/Drivetrain"), new("IN", "Intake", "2027/Robot/Intake")],
        };
        var msg = Pdm.Portal.Admin.AdminService.Describe(old, 2028,
            [new("DT", "Drive", "2028/Robot/Drivetrain"), new("SH", "Shooter", "2028/Robot/Shooter")]);
        Assert.Equal("Change settings: season 2027 to 2028; add SH Shooter; remove IN Intake; rename DT Drive", msg);
        Assert.DoesNotContain((char)0x2014, msg);
    }
}

public class TempPasswordTests
{
    [Fact]
    public void IsLongEnoughForGitea()
    {
        for (var i = 0; i < 2000; i++)
        {
            var p = Pdm.Portal.Admin.TempPassword.Make();
            Assert.True(p.Length >= 12, p);
            Assert.True(Pdm.Portal.Admin.TempPassword.LooksRight(p), p);
        }
    }
}

public class LibraryIndexTests
{
    [Theory]
    [InlineData("Library/Electronics/Motors/6147-27-LB-0101 CTRE WCP-0940 Kraken X60.SLDPRT", "Electronics", "Motors")]
    [InlineData("Library/Electronics/6147-27-LB-0020 REV Robotics REV-21-1650 NEO V1.1 Motor.SLDPRT", "Electronics", "Motors")]
    [InlineData("Library/Electronics/6147-27-LB-0025 REV Robotics REV-21-3005 3in MAXSwerve Module.SLDPRT", "Motion", "Swerve")]
    [InlineData("Library/Hardware/6147-27-LB-0006 10-32 Hex Nut.SLDPRT", "Hardware", "Nuts and washers")]
    [InlineData("Library/Hardware/6147-27-LB-0014 1-8in Blind Rivet x 1-4in.SLDPRT", "Hardware", "Rivets")]
    [InlineData("Library/Motion/Bearings/Deep/6147-27-LB-0200 Bearing.SLDPRT", "Motion", "Bearings")]
    [InlineData("Library/Other/6147-27-LB-0300 Andymark Motor Mount.SLDPRT", "Other", "Other")]
    [InlineData("2027/Field/6147-27-FK-0001 Hub.SLDASM", LibraryIndex.FieldGroup, "2027 Field")]
    [InlineData("2027/kop/6147-27-FK-0002 Bumper.SLDPRT", LibraryIndex.FieldGroup, "2027 KoP")]
    public void PlacesLibraryFiles(string path, string group, string category)
    {
        Assert.Equal((group, category), LibraryIndex.Place(path, "Library", null));
    }

    [Theory]
    [InlineData("2027/Robot/Intake/6147-27-IN-0001 Plate.SLDPRT")]
    [InlineData("Library Old/Hardware/x.SLDPRT")]
    [InlineData("2027/Robot/Field/x.SLDPRT")]
    public void LeavesOtherFilesOut(string path) => Assert.Null(LibraryIndex.Place(path, "Library", null));

    [Fact]
    public void ReadsSourceFromCardOrNotes()
    {
        var notes = JsonDocument.Parse("""{"Notes":"Source: https://www.revrobotics.com/rev-21-1650/. License: CC BY-NC-SA 4.0."}""").RootElement;
        Assert.Equal("https://www.revrobotics.com/rev-21-1650/", LibraryIndex.Source(notes));
        var card = JsonDocument.Parse("""{"Source":"https://wcproducts.com/products/x","Notes":"Source: https://a.example/."}""").RootElement;
        Assert.Equal("https://wcproducts.com/products/x", LibraryIndex.Source(card));
        Assert.Null(LibraryIndex.Source(JsonDocument.Parse("""{"Source":"http://plain.example/"}""").RootElement));
    }

    [Fact]
    public void BuildsSortedItemsWithVendorFields()
    {
        PdmFile F(long id, string path, string kind, string props, bool deleted = false) => new()
        {
            Id = id, Repo = "vault", Path = path, Name = System.IO.Path.GetFileName(path), Kind = kind, Deleted = deleted,
            Properties = JsonDocument.Parse(props), LatestVersionId = id, State = FileState.Released,
        };
        var files = new[]
        {
            F(1, "Library/Hardware/Screws/b.SLDPRT", "part", "{}"),
            F(2, "Library/Electronics/Motors/a.SLDPRT", "part", """{"Name":"Kraken X60","Vendor":"CTRE","Vendor PN":"WCP-0940"}"""),
            F(3, "Library/Electronics/Motors/a.SLDDRW", "drawing", "{}"),
            F(4, "Library/Hardware/Screws/c.SLDPRT", "part", "{}", deleted: true),
            F(5, "2027/Robot/x.SLDPRT", "part", "{}"),
        };
        var items = LibraryIndex.Build(files, "Library", new Dictionary<long, string?> { [2] = "oid2" });
        Assert.Equal(new long[] { 2, 1 }, items.Select(i => i.File.Id));
        Assert.Equal("CTRE", items[0].Vendor);
        Assert.Equal("Kraken X60", items[0].Name);
        Assert.Equal("WCP-0940", items[0].VendorPn);
        Assert.Equal("oid2", items[0].PreviewOid);
    }

    [Fact]
    public void LibraryRootComesFromSettings()
    {
        var s = JsonDocument.Parse("""{"subsystems":[{"code":"LB","name":"Library","folder":"Parts/Library/"}]}""").RootElement;
        Assert.Equal("Parts/Library", LibraryIndex.LibraryRoot(s));
        Assert.Equal("Library", LibraryIndex.LibraryRoot(null));
    }
}

public class LibraryRequestTests
{
    private static LibraryRequestBody Good() => new(null, "CTRE", "WCP-0940", "Kraken X60", "Electronics/Motors", null,
        "https://store.ctr-electronics.com/products/kraken-x60", null);

    [Fact]
    public void GoodRequestPasses() => Assert.Null(LibraryApi.Problem(Good()));

    [Fact]
    public void BadFieldsAreExplained()
    {
        Assert.NotNull(LibraryApi.Problem(Good() with { Vendor = "" }));
        Assert.NotNull(LibraryApi.Problem(Good() with { VendorPn = "WCP 0940" }));
        Assert.NotNull(LibraryApi.Problem(Good() with { Name = "Kraken/X60" }));
        Assert.NotNull(LibraryApi.Problem(Good() with { Category = "Motors" }));
        Assert.NotNull(LibraryApi.Problem(Good() with { SourcePage = "http://a.example/" }));
        Assert.NotNull(LibraryApi.Problem(Good() with { Url = "ftp://a.example/k.step" }));
        Assert.All(LibraryIndex.Categories, c => Assert.Null(LibraryApi.Problem(Good() with { Category = c })));
    }

    [Fact]
    public void OnlyStepAndZipFilesAreTaken()
    {
        Assert.True(LibraryApi.StepOrZip(Encoding.ASCII.GetBytes("ISO-10303-21;\nHEADER;")));
        Assert.True(LibraryApi.StepOrZip([(byte)'P', (byte)'K', 3, 4]));
        Assert.False(LibraryApi.StepOrZip(Encoding.ASCII.GetBytes("<html>Access denied</html>")));
        Assert.False(LibraryApi.StepOrZip([]));
    }
}

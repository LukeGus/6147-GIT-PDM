using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pdm.Portal.Endpoints;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;
using Pdm.Portal.Storage;

namespace Pdm.Portal.Tests;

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
        const string cad = "2027/Robot/DT Drivetrain/6147-27-DT-0104 Bracket.SLDPRT";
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

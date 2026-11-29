using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pdm.Portal.Indexing;
using Pdm.Portal.Web;

namespace Pdm.Portal.Tests;

// Website check in: data card rules, meta files, upload checks and hook messages.
public class WebWorkTests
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

    [Theory]
    [InlineData("6147-27-SH-0102 Cayden(1).SLDPRT", "6147-27-SH-0102 Cayden.SLDPRT")]
    [InlineData("6147-27-SH-0102 Cayden (2).SLDPRT", "6147-27-SH-0102 Cayden.SLDPRT")]
    [InlineData("6147-27-SH-0100 Shooter (12).sldasm", "6147-27-SH-0100 Shooter.sldasm")]
    [InlineData("6147-27-SH-0102 Cayden.SLDPRT", "6147-27-SH-0102 Cayden.SLDPRT")]
    [InlineData("Pack (1).zip", "Pack (1).zip")]
    [InlineData("(1).SLDPRT", "(1).SLDPRT")]
    public void Browser_copy_numbers_are_dropped(string uploaded, string expected) =>
        Assert.Equal(expected, Staging.WithoutCopyNumber(uploaded));

    private static CardRules Rules()
    {
        var text = File.ReadAllText(Path.Combine(Root, "vault-seed", "content", ".pdm", "settings.json"))
            .Replace("@SEASON@", "2027").Replace("@LIBRARY_SUBSYSTEM@", "LB").Replace("@LIBRARY_FOLDER@", "Library")
            .Replace("@FIELD_KOP_SUBSYSTEM@", "FK").Replace("@FIELD_KOP_FOLDER@", "2027/Field");
        using var doc = JsonDocument.Parse(text);
        return CardRules.Parse(doc.RootElement);
    }

    private static Json.Schema.JsonSchema Schema()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Root, "vault-seed", "content", ".pdm", "schema", "meta.schema.json"));
        return new MetaValidator().Schema(Convert.ToHexString(SHA256.HashData(bytes)), bytes)!;
    }

    private static string? Valid(JsonObject meta, string path)
    {
        using var doc = JsonDocument.Parse(meta.ToJsonString());
        return MetaValidator.Check(Schema(), doc.RootElement, path);
    }

    [Fact]
    public void New_part_gets_a_valid_card_filled_from_its_name_and_folder()
    {
        var rules = Rules();
        const string path = "2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT";
        var meta = WebCard.Build(rules, path, null, null, "Cayden Lee");
        Assert.Null(Valid(meta, path));
        var (props, configs) = WebCard.Values(meta);
        Assert.Equal("6147-27-DT-0104", props["Number"]);
        Assert.Equal("Bracket", props["Name"]);
        Assert.Equal("Cayden Lee", props["Designer"]);
        Assert.Equal("DT", props["Subsystem"]);
        Assert.Equal("Default", Assert.Single(configs).Key);
        Assert.Empty(WebCard.Check(rules, path, props, configs));
        Assert.Equal("6147-27-DT-0104", meta["number"]!.GetValue<string>());
    }

    [Fact]
    public void Web_edits_keep_what_only_solidworks_knows()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT";
        var previous = JsonNode.Parse("""
            {"schemaVersion":1,"path":"2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT","number":"6147-27-IN-0101","kind":"part","swVersion":2026,
             "properties":{"Number":"6147-27-IN-0101","Description":"Old Plate","Designer":"Sam","Subsystem":"IN"},
             "configurations":[{"name":"Default","properties":{"Material":"PLA"},"mass":0.084,"material":"PLA"}],
             "references":[],"mass":0.084,"material":"PLA"}
            """)!.AsObject();
        var edit = new CardEdit(new() { ["Designer"] = "Someone else" },
            [new CardConfig("Default", new() { ["Process"] = "3D print" })], null);
        var meta = WebCard.Build(rules, path, previous, edit, "Cayden");
        Assert.Null(Valid(meta, path));
        Assert.Equal(0.084m, meta["mass"]!.GetValue<decimal>());
        var config = meta["configurations"]![0]!;
        Assert.Equal("PLA", config["properties"]!["Material"]!.GetValue<string>());
        Assert.Equal("3D print", config["properties"]!["Process"]!.GetValue<string>());
        // Designer is filled by the add-in, so a web edit does not change it.
        Assert.Equal("Sam", meta["properties"]!["Designer"]!.GetValue<string>());
        // A card from before the rename gives its Description as the Name.
        Assert.Equal("Old Plate", meta["properties"]!["Name"]!.GetValue<string>());
    }

    [Fact]
    public void Material_from_the_team_list_sets_the_weight()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT";
        var previous = JsonNode.Parse("""
            {"schemaVersion":1,"path":"2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT","number":"6147-27-IN-0101","kind":"part","swVersion":2026,
             "properties":{"Number":"6147-27-IN-0101","Name":"Plate","Designer":"Sam","Subsystem":"IN"},
             "configurations":[{"name":"Default","properties":{"Material":"PLA","Model volume (cm3)":"100","Mass source":"SOLIDWORKS"},"mass":0.124,"material":"PLA"}],
             "references":[],"mass":0.124,"material":"PLA"}
            """)!.AsObject();
        var materials = new List<Frc6147.Pdm.Core.Vault.MaterialProfile>
        {
            new() { Name = "PLA", DensityKgM3 = 1240 },
            new() { Name = "6061-T6", DensityKgM3 = 2700 },
        };
        var edit = new CardEdit(null, [new CardConfig("Default", new() { ["Material"] = "6061-T6" })], null);
        var meta = WebCard.Build(rules, path, previous, edit, "Cayden", materials: materials);
        Assert.Null(Valid(meta, path));
        Assert.Equal(0.27m, meta["configurations"]![0]!["mass"]!.GetValue<decimal>());
        Assert.Equal("6061-T6", meta["material"]!.GetValue<string>());
        Assert.Equal(0.27m, meta["mass"]!.GetValue<decimal>());
        Assert.Equal("Material", meta["configurations"]![0]!["properties"]!["Mass source"]!.GetValue<string>());
    }

    [Fact]
    public void A_typed_weight_wins_until_it_is_cleared()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/6147-27-IN-0102 Clip.SLDPRT";
        var previous = JsonNode.Parse("""
            {"schemaVersion":1,"path":"2027/Robot/Intake/6147-27-IN-0102 Clip.SLDPRT","number":"6147-27-IN-0102","kind":"part","swVersion":2026,
             "properties":{"Number":"6147-27-IN-0102","Name":"Clip","Designer":"Sam","Subsystem":"IN"},
             "configurations":[{"name":"Default","properties":{"Material":"PLA","Model volume (cm3)":"100","Mass source":"SOLIDWORKS"},"mass":0.124,"material":"PLA"}],
             "references":[],"mass":0.124,"material":"PLA"}
            """)!.AsObject();
        var materials = new List<Frc6147.Pdm.Core.Vault.MaterialProfile> { new() { Name = "PLA", DensityKgM3 = 1240 }, new() { Name = "ABS", DensityKgM3 = 1040 } };
        var typed = WebCard.Build(rules, path, previous, new CardEdit(null, [new CardConfig("Default", new(), "0.2")], null), "Sam", materials: materials);
        Assert.Null(Valid(typed, path));
        Assert.Equal(0.2m, typed["mass"]!.GetValue<decimal>());
        Assert.Equal("Measured", typed["configurations"]![0]!["properties"]!["Mass source"]!.GetValue<string>());

        // A new material keeps the typed weight.
        var abs = WebCard.Build(rules, path, typed, new CardEdit(null, [new CardConfig("Default", new() { ["Material"] = "ABS" })], null), "Sam", materials: materials);
        Assert.Equal(0.2m, abs["mass"]!.GetValue<decimal>());

        var back = WebCard.Build(rules, path, abs, new CardEdit(null, [new CardConfig("Default", new() { ["Material"] = "ABS" }, "")], null), "Sam", materials: materials);
        Assert.Equal(0.104m, back["mass"]!.GetValue<decimal>());
        Assert.Equal("Material", back["configurations"]![0]!["properties"]!["Mass source"]!.GetValue<string>());

        // Without a model volume, clearing the typed weight leaves no weight rather than an old one.
        var noVolume = JsonNode.Parse(typed.ToJsonString())!.AsObject();
        ((JsonObject)noVolume["configurations"]![0]!["properties"]!).Remove("Model volume (cm3)");
        var cleared = WebCard.Build(rules, path, noVolume, new CardEdit(null, [new CardConfig("Default", new(), "")], null), "Sam", materials: materials);
        Assert.Null(cleared["mass"]);
        Assert.Null(cleared["configurations"]![0]!["mass"]);

        Assert.Throws<Pdm.Portal.Numbers.PortalProblem>(() =>
            WebCard.Build(rules, path, previous, new CardEdit(null, [new CardConfig("Default", new(), "heavy")], null), "Sam", materials: materials));
    }

    [Fact]
    public void Assembly_parts_list_comes_from_the_web_card()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/6147-27-IN-0100 Intake.SLDASM";
        var edit = new CardEdit(null, null, [new MetaRef("2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", null, 2)]);
        var meta = WebCard.Build(rules, path, null, edit, "Cayden");
        Assert.Null(Valid(meta, path));
        Assert.Equal(2, meta["references"]![0]!["quantity"]!.GetValue<int>());
    }

    [Fact]
    public void Drawings_have_no_configurations_or_quantities()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDDRW";
        var edit = new CardEdit(null, null, [new MetaRef("2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT", null, 3)]);
        var meta = WebCard.Build(rules, path, null, edit, "Cayden");
        Assert.Null(Valid(meta, path));
        Assert.Empty(meta["configurations"]!.AsArray());
        Assert.Null(meta["references"]![0]!["quantity"]);
    }

    [Fact]
    public void A_file_without_a_number_is_refused()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/Bracket.SLDPRT";
        var meta = WebCard.Build(rules, path, null, null, "Cayden");
        var (props, configs) = WebCard.Values(meta);
        Assert.Contains(WebCard.Check(rules, path, props, configs), p => p.Contains("must start with a part number"));
    }

    [Fact]
    public void Release_needs_material_and_process()
    {
        var rules = Rules();
        const string path = "2027/Robot/Intake/6147-27-IN-0101 Plate.SLDPRT";
        var meta = WebCard.Build(rules, path, null, null, "Cayden", new Dictionary<string, string> { ["Revision"] = "A", ["State"] = "Released" });
        var (props, configs) = WebCard.Values(meta);
        var problems = WebCard.Check(rules, path, props, configs, release: true);
        Assert.Contains(problems, p => p.Contains("Material"));
        Assert.Contains(problems, p => p.Contains("Process"));
        Assert.Equal("A", props["Revision"]);
    }

    [Fact]
    public void Text_matches_the_add_in_format()
    {
        var meta = WebCard.Build(Rules(), "Library/Hardware/6147-27-LB-0001 Nut.SLDPRT", null, null, "Cayden");
        var text = WebCard.ToText(meta);
        Assert.EndsWith("}\n", text);
        Assert.DoesNotContain("\r", text);
        Assert.StartsWith("{\n  \"schemaVersion\": 1,\n  \"path\": ", text);
    }

    [Fact]
    public void Cad_checks_catch_the_usual_mistakes()
    {
        var oid = new string('a', 64);
        Assert.All(UploadChecks.Cad("Bracket.SLDPRT", 5000, new string('b', 64), "bracket.sldprt", oid), c => Assert.True(c.Ok));
        Assert.Contains(UploadChecks.Cad("Bracket (1).SLDPRT", 5000, "x", "Bracket.SLDPRT", oid), c => !c.Ok && c.Text.Contains("same name"));
        Assert.Contains(UploadChecks.Cad("Bracket.SLDPRT", 5000, oid, "Bracket.SLDPRT", oid), c => !c.Ok && c.Text.Contains("press Save"));
        Assert.Contains(UploadChecks.Cad("Bracket.SLDPRT", 10, "x", "Bracket.SLDPRT", null), c => !c.Ok && c.Text.Contains("empty"));
    }

    [Theory]
    [InlineData("a.pdf", "%PDF-1.7 rest", true)]
    [InlineData("a.pdf", "hello", false)]
    [InlineData("a.step", "ISO-10303-21;\nHEADER;", true)]
    [InlineData("a.step", "solid x", false)]
    [InlineData("a.stl", "solid part\nfacet", true)]
    [InlineData("a.dxf", "  0\nSECTION\n  2\nHEADER", true)]
    [InlineData("a.dxf", "nope", false)]
    [InlineData("a.glb", "glTF\u0002\0\0\0", true)]
    [InlineData("a.exe", "MZ", false)]
    public void Export_checks_look_at_the_first_bytes(string name, string head, bool ok)
    {
        var bytes = Encoding.ASCII.GetBytes(head);
        Assert.Equal(ok, UploadChecks.Export(name, bytes, bytes.Length) == null);
    }

    [Fact]
    public void Binary_stl_is_checked_by_its_length()
    {
        var head = new byte[84];
        BitConverter.GetBytes(2u).CopyTo(head, 80);
        Assert.Null(UploadChecks.Export("a.stl", head, 84 + 100));
        Assert.NotNull(UploadChecks.Export("a.stl", head, 84 + 99));
    }

    [Fact]
    public void Hook_message_keeps_only_the_plain_words()
    {
        const string git = "remote: \nremote: Your check-in was stopped. Nothing was changed on the server.\n" +
            "remote:   Bracket.SLDPRT is checked out by sam. Ask sam to check it in first.\n" +
            "remote: Your changes are still on your computer.\nremote: error: hook declined to update refs/heads/main\n" +
            " ! [remote rejected] abc -> main (pre-receive hook declined)\nerror: failed to push some refs";
        var msg = WebCommitter.HookMessage(git);
        Assert.NotNull(msg);
        Assert.Contains("checked out by sam", msg);
        Assert.DoesNotContain("still on your computer", msg);
        Assert.DoesNotContain("error:", msg);
        Assert.Null(WebCommitter.HookMessage("To http://x\n ! [rejected] main -> main (fetch first)"));
    }

    [Theory]
    [InlineData("Bracket.SLDPRT", "Bracket.SLDPRT")]
    [InlineData("folder/sub/Bracket.SLDPRT", "Bracket.SLDPRT")]
    [InlineData("C:\\Users\\a\\Bracket.SLDPRT", "Bracket.SLDPRT")]
    public void Upload_names_lose_their_folders(string name, string clean) => Assert.Equal(clean, Staging.CleanName(name));

    [Theory]
    [InlineData("a:b.SLDPRT")]
    [InlineData("..")]
    [InlineData("name. ")]
    [InlineData("what?.SLDPRT")]
    public void Upload_names_that_break_windows_are_refused(string name) =>
        Assert.Throws<Pdm.Portal.Numbers.PortalProblem>(() => Staging.CleanName(name));

    [Fact]
    public void Lfs_pointer_round_trips()
    {
        var oid = new string('c', 64);
        var p = LfsPointer.Parse(WebWork.Pointer(oid, 1234));
        Assert.Equal((oid, 1234L), p);
    }
}

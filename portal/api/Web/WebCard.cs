using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Frc6147.Pdm.Core.Vault;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Web;

public sealed record CardField(string Name, string Type, string? List, string Level, string[] AppliesTo, string FilledBy,
    bool RequiredAtCheckIn, bool RequiredAtRelease, string? RequiredForReleaseProcess);

public sealed record CardRules(VaultSettings Settings, List<CardField> Fields, Dictionary<string, List<string>> Lists, int SwVersion)
{
    public static CardRules Parse(JsonElement e)
    {
        var fields = new List<CardField>();
        if (e.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
            foreach (var p in props.EnumerateArray())
                fields.Add(new CardField(
                    p.GetProperty("name").GetString()!,
                    p.TryGetProperty("type", out var t) ? t.GetString() ?? "text" : "text",
                    p.TryGetProperty("list", out var l) ? l.GetString() : null,
                    p.TryGetProperty("level", out var lv) ? lv.GetString() ?? "file" : "file",
                    p.TryGetProperty("appliesTo", out var a) ? a.EnumerateArray().Select(x => x.GetString()!).ToArray() : [],
                    p.TryGetProperty("filledBy", out var f) ? f.GetString() ?? "user" : "user",
                    p.TryGetProperty("requiredAtCheckIn", out var rc) && rc.GetBoolean(),
                    p.TryGetProperty("requiredAtRelease", out var rr) && rr.GetBoolean(),
                    p.TryGetProperty("requiredForReleaseProcess", out var rp) ? rp.GetString() : null));
        var lists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (e.TryGetProperty("lists", out var ls) && ls.ValueKind == JsonValueKind.Object)
            foreach (var kv in ls.EnumerateObject())
                lists[kv.Name] = kv.Value.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
        var sw = e.TryGetProperty("swVersion", out var s) && s.TryGetInt32(out var sv) ? sv : 2026;
        return new CardRules(VaultSettings.Parse(e), fields, lists, sw);
    }

    public IEnumerable<CardField> For(string kind) => Fields.Where(f => f.AppliesTo.Contains(kind));

    // Matches a number at the start of a file name, like the add-in does.
    public Regex NumberPrefix()
    {
        var f = Regex.Escape(Settings.Format)
            .Replace(Regex.Escape("{team}"), Settings.Team.ToString())
            .Replace(Regex.Escape("{yy}"), @"\d{2}")
            .Replace(Regex.Escape("{sub}"), "[A-Z]{2}")
            .Replace(Regex.Escape("{seq4}"), @"\d{4}");
        return new Regex("^" + f, RegexOptions.CultureInvariant);
    }

    public string? NumberFromName(string fileName)
    {
        var m = NumberPrefix().Match(fileName);
        return m.Success ? m.Value : null;
    }

    public Subsystem? SubsystemFor(string vaultPath) =>
        Settings.Subsystems.Where(s => s.Folder.Length > 0 && vaultPath.StartsWith(s.Folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.Folder.Length).FirstOrDefault();

    public string Example() => Settings.FormatNumber("DT", 104);
}

// Weight on an edit: null leaves it, "" works it out from the material again, a number in kg is a weight someone typed.
// Mass is the weight now, sent to the website only.
public sealed record CardConfig(string Name, Dictionary<string, string> Properties, string? Weight = null, decimal? Mass = null);

// The data card as the website edits it: file level properties, per configuration properties, and for assemblies
// and drawings the files it uses.
public sealed record CardEdit(Dictionary<string, string>? Properties, List<CardConfig>? Configurations, List<MetaRef>? References);

// Data card rules for website check ins. Same rules as DataCard in the add-in (addin/Pdm.Core/Vault/VaultRules.cs).
public static class WebCard
{
    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Dictionary<string, string> Fill(CardRules rules, string vaultPath, IDictionary<string, string> props, string userName)
    {
        var fills = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kind = VaultPaths.KindFromPath(vaultPath);
        bool Has(string n) => rules.For(kind).Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
        bool Empty(string n) => !props.TryGetValue(n, out var v) || string.IsNullOrWhiteSpace(v);

        var name = Path.GetFileNameWithoutExtension(VaultPaths.FileName(vaultPath));
        var number = rules.NumberFromName(name);
        if (Has("Number") && Empty("Number") && number != null) fills["Number"] = number;
        if (Has("Name") && Empty("Name"))
        {
            // Files made before the rename keep their text in Description.
            var rest = props.TryGetValue("Description", out var old) && !string.IsNullOrWhiteSpace(old) ? old.Trim()
                : number == null ? name : name[number.Length..].Trim(' ', '-', '_');
            if (rest.Length > 0) fills["Name"] = rest;
        }
        if (Has("Designer") && Empty("Designer") && !string.IsNullOrWhiteSpace(userName)) fills["Designer"] = userName;
        if (Has("Subsystem") && Empty("Subsystem"))
        {
            var sub = rules.SubsystemFor(vaultPath)?.Code;
            if (sub == null && number != null)
            {
                var code = number.Split('-').FirstOrDefault(p => Regex.IsMatch(p, "^[A-Z]{2}$"));
                if (code != null && rules.Settings.Subsystems.Any(s => s.Code == code)) sub = code;
            }
            if (sub == null && vaultPath.StartsWith("Library/", StringComparison.OrdinalIgnoreCase)) sub = "Library";
            if (sub != null) fills["Subsystem"] = sub;
        }
        return fills;
    }

    public static List<string> Check(CardRules rules, string vaultPath, IDictionary<string, string> fileProps,
        IList<KeyValuePair<string, IDictionary<string, string>>> configs, bool release = false)
    {
        var problems = new List<string>();
        var kind = VaultPaths.KindFromPath(vaultPath);
        var file = VaultPaths.FileName(vaultPath);
        foreach (var p in rules.For(kind).Where(p => p.RequiredAtCheckIn || release && p.RequiredAtRelease))
        {
            if (p.Level == "configuration" && kind != "drawing")
            {
                foreach (var c in ReleaseRequirements.WithFileFallback(fileProps, configs))
                    if ((!c.Value.TryGetValue(p.Name, out var cv) || string.IsNullOrWhiteSpace(cv)) &&
                        (!fileProps.TryGetValue(p.Name, out var fv) || string.IsNullOrWhiteSpace(fv)))
                        problems.Add(file + ": fill in " + p.Name + (c.Key.Length == 0 ? "." : " for configuration " + c.Key + "."));
            }
            else if (!fileProps.TryGetValue(p.Name, out var v) || string.IsNullOrWhiteSpace(v))
            {
                if (p.Name == "Number")
                    problems.Add(file + ": the file name must start with a part number, like " + rules.Example() +
                                 ". Use New file to get a number.");
                else if (p.Name == "Subsystem" && rules.SubsystemFor(vaultPath) == null &&
                         !vaultPath.StartsWith("Library/", StringComparison.OrdinalIgnoreCase))
                    problems.Add(file + ": this folder is not a subsystem folder, so the file has no subsystem. Put it in one of these: " +
                                 string.Join(", ", rules.Settings.Subsystems.Select(s => s.Folder)) + ".");
                else
                    problems.Add(file + ": fill in " + p.Name + ".");
            }
        }
        if (release)
            problems.AddRange(ReleaseRequirements.Missing(
                rules.For(kind).Where(p => p.RequiredForReleaseProcess != null)
                    .Select(p => (p.Name, p.RequiredForReleaseProcess!, p.Level == "configuration")),
                fileProps, configs).Select(issue => file + ": " + issue));
        if (fileProps.TryGetValue("Number", out var num) && !string.IsNullOrWhiteSpace(num))
        {
            var m = rules.NumberPrefix().Match(num);
            if (!m.Success || m.Length != num.Length)
                problems.Add(file + ": the number " + num + " does not look like " + rules.Example() + ".");
            else if (!file.StartsWith(num, StringComparison.OrdinalIgnoreCase))
                problems.Add(file + ": the file name must start with its number " + num + ".");
        }
        return problems;
    }

    // Builds the meta file for a website check in from the last one (or a new one), with the card edits applied.
    // Configurations, mass and material that only SOLIDWORKS knows are kept from the last check in.
    public static JsonObject Build(CardRules rules, string vaultPath, JsonObject? previous, CardEdit? edit, string userName,
        IReadOnlyDictionary<string, string>? forced = null, IReadOnlyList<MaterialProfile>? materials = null)
    {
        var kind = VaultPaths.KindFromPath(vaultPath);
        var o = previous?.DeepClone() as JsonObject ?? new JsonObject();
        o["schemaVersion"] = 1;
        o["path"] = vaultPath;
        o["kind"] = kind;
        if (o["swVersion"] is not JsonValue) o["swVersion"] = rules.SwVersion;

        var props = Props(o["properties"]);
        var userFields = rules.For(kind).Where(f => f.FilledBy == "user" && f.Level == "file").Select(f => f.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (edit?.Properties != null)
            foreach (var (k, v) in edit.Properties)
                if (userFields.Contains(k)) Set(props, Canonical(rules, k), v);
        // A file that moved or got a new name keeps the name parts the add-in owns in step with the file name.
        var name = Path.GetFileNameWithoutExtension(VaultPaths.FileName(vaultPath));
        var number = rules.NumberFromName(name);
        if (number != null && rules.For(kind).Any(f => f.Name == "Number")) props["Number"] = number;
        if (forced != null) foreach (var (k, v) in forced) Set(props, k, v);
        foreach (var (k, v) in Fill(rules, vaultPath, props, userName)) props[k] = v;

        var configs = new List<(string Name, JsonObject Node)>();
        if (kind != "drawing")
        {
            if (o["configurations"] is JsonArray ca)
                foreach (var c in ca.OfType<JsonObject>())
                    configs.Add((c["name"]?.ToString() ?? "", (JsonObject)c.DeepClone()));
            if (configs.Count == 0) configs.Add(("Default", new JsonObject { ["name"] = "Default", ["properties"] = new JsonObject() }));
            if (edit?.Configurations != null)
                foreach (var ce in edit.Configurations)
                {
                    var hit = configs.FirstOrDefault(c => c.Name == ce.Name);
                    if (hit.Node == null) continue;
                    var cp = Props(hit.Node["properties"]);
                    foreach (var (k, v) in ce.Properties)
                        if (rules.For(kind).Any(f => f.Name.Equals(k, StringComparison.OrdinalIgnoreCase) && f.Level == "configuration" && f.FilledBy == "user"))
                            Set(cp, Canonical(rules, k), v);
                    hit.Node["properties"] = ToObject(cp);
                    if (ce.Weight != null && kind != "drawing") SetWeight(hit.Node, ce.Weight);
                }
        }
        if (kind == "part" && materials is { Count: > 0 })
            foreach (var (_, node) in configs) Weigh(node, materials);
        if (configs.Count == 1)
        {
            if (configs[0].Node["mass"] is JsonValue m) o["mass"] = m.DeepClone();
            else o.Remove("mass");
            if (configs[0].Node["material"] is JsonValue mat) o["material"] = mat.DeepClone();
        }
        o["configurations"] = new JsonArray(configs.Select(c => (JsonNode)c.Node).ToArray());

        if (edit?.References != null && kind != "part")
        {
            var refs = new JsonArray();
            foreach (var r in edit.References.Where(r => !string.IsNullOrWhiteSpace(r.Path)))
            {
                var ro = new JsonObject { ["path"] = r.Path.Replace('\\', '/') };
                if (!string.IsNullOrWhiteSpace(r.Configuration)) ro["configuration"] = r.Configuration;
                if (kind == "assembly") ro["quantity"] = Math.Max(1, r.Quantity ?? 1);
                refs.Add(ro);
            }
            o["references"] = refs;
        }
        if (o["references"] is not JsonArray) o["references"] = new JsonArray();
        o["properties"] = ToObject(props);
        o["number"] = props.TryGetValue("Number", out var n) && !string.IsNullOrWhiteSpace(n) ? JsonValue.Create(n) : null;
        return Ordered(o);
    }

    private static void SetWeight(JsonObject config, string weight)
    {
        var props = Props(config["properties"]);
        if (weight.Trim().Length == 0)
        {
            if (!props.TryGetValue("Mass source", out var was) || was != "Measured") return;
            props.Remove("Mass source");
            config.Remove("mass");
            // Weigh below works it out again from the material.
            config.Remove("material");
        }
        else
        {
            if (!decimal.TryParse(weight, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var kg) ||
                kg <= 0 || kg > 10_000)
                throw new PortalProblem(400, "Type the weight as a number bigger than 0.");
            config["mass"] = JsonValue.Create(Math.Round(kg, 6));
            props["Mass source"] = "Measured";
        }
        config["properties"] = ToObject(props);
    }

    // A material picked on the website sets the weight from the model volume SOLIDWORKS saved and the material's density,
    // the same way SOLIDWORKS does. A measured weight stays. The add-in sets the real SOLIDWORKS material at its next check out.
    private static void Weigh(JsonObject config, IReadOnlyList<MaterialProfile> materials)
    {
        var props = Props(config["properties"]);
        if (!props.TryGetValue("Material", out var name) || materials.FirstOrDefault(x => x.Name == name) is not { } m) return;
        if (config["material"]?.ToString() == name && config["mass"] != null) return;
        config["material"] = name;
        if (props.TryGetValue("Mass source", out var source) && source == "Measured") return;
        if (!props.TryGetValue("Model volume (cm3)", out var v) ||
            !double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cm3) ||
            cm3 <= 0 || !MaterialCatalog.Positive(m.DensityKgM3)) return;
        config["mass"] = JsonValue.Create(Math.Round((decimal)(cm3 * m.DensityKgM3 / 1_000_000), 6));
        props["Mass source"] = "Material";
        config["properties"] = ToObject(props);
    }

    public static (Dictionary<string, string> File, List<KeyValuePair<string, IDictionary<string, string>>> Configs) Values(JsonObject meta)
    {
        var configs = new List<KeyValuePair<string, IDictionary<string, string>>>();
        if (meta["configurations"] is JsonArray ca)
            foreach (var c in ca.OfType<JsonObject>())
                configs.Add(new(c["name"]?.ToString() ?? "", Props(c["properties"])));
        return (Props(meta["properties"]), configs);
    }

    public static string ToText(JsonObject o) => o.ToJsonString(Write).Replace("\r\n", "\n") + "\n";

    private static string Canonical(CardRules rules, string name) =>
        rules.Fields.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name ?? name;

    private static void Set(Dictionary<string, string> props, string key, string? value)
    {
        var existing = props.Keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing != null) props.Remove(existing);
        if (!string.IsNullOrWhiteSpace(value)) props[key] = value.Trim();
    }

    private static Dictionary<string, string> Props(JsonNode? n) =>
        n is JsonObject o
            ? o.Where(kv => kv.Value is JsonValue).ToDictionary(kv => kv.Key, kv => kv.Value!.ToString(), StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);

    private static JsonObject ToObject(Dictionary<string, string> p)
    {
        var o = new JsonObject();
        foreach (var kv in p.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)) o[kv.Key] = kv.Value;
        return o;
    }

    // Same key order as the add-in writes.
    private static JsonObject Ordered(JsonObject o)
    {
        string[] order = ["schemaVersion", "path", "number", "kind", "swVersion", "properties", "configurations", "references", "mass", "material"];
        var r = new JsonObject();
        foreach (var k in order)
            if (o.TryGetPropertyValue(k, out var v)) r[k] = v?.DeepClone();
        foreach (var (k, v) in o)
            if (!order.Contains(k)) r[k] = v?.DeepClone();
        return r;
    }
}

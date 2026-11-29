using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pdm.Portal.Indexing;

public static partial class VaultPaths
{
    public const string MetaPrefix = ".pdm/meta/";
    public const string SettingsPath = ".pdm/settings.json";
    public const string MetaSchemaPath = ".pdm/schema/meta.schema.json";

    public static bool IsMeta(string path) =>
        path.StartsWith(MetaPrefix, StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    public static string MetaToCad(string metaPath) => metaPath[MetaPrefix.Length..^".json".Length];
    public static string CadToMeta(string cadPath) => MetaPrefix + cadPath + ".json";

    // Maps a changed path to the CAD file it belongs to (meta files belong to their CAD file).
    public static string ToCad(string path) => IsMeta(path) ? MetaToCad(path) : path;

    public static string KindFromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".sldprt" => "part",
        ".sldasm" => "assembly",
        ".slddrw" => "drawing",
        _ => "other",
    };

    public static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
    public static string Folder(string path) => path.LastIndexOf('/') is var i and >= 0 ? path[..i] : "";

    // "6147-27-DT-0104 Bracket.SLDPRT" gives "Bracket".
    public static string DescriptionFromName(string path, string? number)
    {
        var name = Path.GetFileNameWithoutExtension(FileName(path));
        if (!string.IsNullOrEmpty(number) && name.StartsWith(number, StringComparison.OrdinalIgnoreCase))
            name = name[number.Length..].Trim();
        return name;
    }

    // Words for full text search: letters and digits only, plus the number without dashes.
    public static string SearchText(string? number, string path, IEnumerable<string> values)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(number))
        {
            sb.Append(number).Append(' ');
            sb.Append(NotWord().Replace(number, "")).Append(' ');
        }
        sb.Append(path).Append(' ');
        foreach (var v in values) sb.Append(v).Append(' ');
        return NotWord().Replace(sb.ToString(), " ").Trim().ToLowerInvariant();
    }

    // Turns user text into a prefix tsquery, or null if no words.
    public static string? TsQuery(string q)
    {
        var words = NotWord().Replace(q, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.ToLowerInvariant()).Take(10).ToList();
        if (words.Count == 0) return null;
        return string.Join(" & ", words.Select(w => w + ":*"));
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWord();
}

public sealed record MetaRef(string Path, string? Configuration, int? Quantity);

public sealed record MetaInfo(
    string Path, string? Number, string Kind, Dictionary<string, string> Properties,
    List<(string Name, Dictionary<string, string> Properties)> Configurations, List<MetaRef> References)
{
    public IEnumerable<string> AllValues =>
        Properties.Values.Concat(Configurations.SelectMany(c => c.Properties.Values));

    // The card's Name. Files from before the rename have it as Description.
    public string? Description =>
        Properties.TryGetValue("Name", out var n) && n.Length > 0 ? n :
        Properties.TryGetValue("Description", out var d) && d.Length > 0 ? d : null;

    public static MetaInfo Parse(JsonNode root)
    {
        static Dictionary<string, string> Props(JsonNode? n) =>
            n is JsonObject o
                ? o.Where(kv => kv.Value is JsonValue).ToDictionary(kv => kv.Key, kv => kv.Value!.ToString())
                : new();

        var configs = new List<(string, Dictionary<string, string>)>();
        if (root["configurations"] is JsonArray ca)
            foreach (var c in ca.OfType<JsonObject>())
                configs.Add((c["name"]?.ToString() ?? "", Props(c["properties"])));

        var refs = new List<MetaRef>();
        if (root["references"] is JsonArray ra)
            foreach (var r in ra.OfType<JsonObject>())
            {
                var p = r["path"]?.ToString();
                if (string.IsNullOrEmpty(p)) continue;
                int? q = r["quantity"] is JsonValue qv && qv.TryGetValue<int>(out var qi) ? qi : null;
                refs.Add(new MetaRef(p, r["configuration"]?.ToString(), q));
            }

        var number = root["number"] is JsonValue nv && nv.TryGetValue<string>(out var ns) ? ns : null;
        return new MetaInfo(root["path"]?.ToString() ?? "", number, root["kind"]?.ToString() ?? "other",
            Props(root["properties"]), configs, refs);
    }
}

public sealed record Subsystem(string Code, string Name, string Folder);

// The parts of .pdm/settings.json the portal uses.
public sealed record VaultSettings(int Team, int Season, string Format, int AssemblyStep, int ReserveDays,
    List<Subsystem> Subsystems, string RevFirst, List<string> RevSkip)
{
    public static VaultSettings Default(int team, int season) =>
        new(team, season, "{team}-{yy}-{sub}-{seq4}", 100, 7, new(), "A", new() { "I", "O", "Q", "S", "X", "Z" });

    public static VaultSettings Parse(JsonElement e)
    {
        var subs = new List<Subsystem>();
        if (e.TryGetProperty("subsystems", out var sa) && sa.ValueKind == JsonValueKind.Array)
            foreach (var s in sa.EnumerateArray())
                subs.Add(new Subsystem(s.GetProperty("code").GetString()!, s.GetProperty("name").GetString()!,
                    s.TryGetProperty("folder", out var f) ? f.GetString() ?? "" : ""));
        var num = e.GetProperty("numbering");
        var rev = e.TryGetProperty("revisions", out var r) ? r : default;
        var skip = new List<string>();
        if (rev.ValueKind == JsonValueKind.Object && rev.TryGetProperty("skip", out var sk))
            skip.AddRange(sk.EnumerateArray().Select(x => x.GetString()!));
        return new VaultSettings(
            e.GetProperty("team").GetInt32(),
            e.GetProperty("season").GetInt32(),
            num.GetProperty("format").GetString()!,
            num.TryGetProperty("assemblyStep", out var st) ? st.GetInt32() : 100,
            num.TryGetProperty("reserveDays", out var rd) ? rd.GetInt32() : 7,
            subs,
            rev.ValueKind == JsonValueKind.Object && rev.TryGetProperty("first", out var fi) ? fi.GetString()! : "A",
            skip);
    }

    public string FormatNumber(string sub, int seq) => Format
        .Replace("{team}", Team.ToString())
        .Replace("{yy}", (Season % 100).ToString("00"))
        .Replace("{sub}", sub)
        .Replace("{seq4}", seq.ToString("0000"));
}

public static class Revisions
{
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    // Next revision after "current" (null gives the first). A..Y, then AA, AB, ... with the same skips.
    public static string Next(string? current, string first, IReadOnlyCollection<string> skip)
    {
        var allowed = Letters.Where(c => !skip.Contains(c.ToString(), StringComparer.OrdinalIgnoreCase)).ToArray();
        if (allowed.Length == 0) throw new InvalidOperationException("No revision letters left after skip");
        if (string.IsNullOrEmpty(current)) return first;
        var digits = current.ToUpperInvariant().Select(c => Array.IndexOf(allowed, c)).ToArray();
        if (digits.Any(d => d < 0)) throw new InvalidOperationException($"Revision {current} uses a skipped letter");
        // Count up like a number in base allowed.Length, where every place starts at the first letter.
        var i = digits.Length - 1;
        while (i >= 0)
        {
            digits[i]++;
            if (digits[i] < allowed.Length) break;
            digits[i] = 0;
            i--;
        }
        var s = new string(digits.Select(d => allowed[d]).ToArray());
        return i < 0 ? allowed[0] + s : s;
    }
}

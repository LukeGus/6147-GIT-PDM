using System.Text.Json;
using System.Text.RegularExpressions;
using Pdm.Portal.Data;

namespace Pdm.Portal.Queries;

public sealed record LibraryItem(FileSummary File, string Group, string Category, string? Name, string? Vendor, string? VendorPn,
    string? Material, string? Source, string? PreviewOid);

// Builds the library list: every part and assembly under the library folder and the season Field and KoP folders.
public static partial class LibraryIndex
{
    public const string FieldGroup = "Field and KoP";

    // Folders under the library folder. Keep in step with LibraryImport.Categories in the add-in.
    public static readonly string[] Categories =
    [
        "Electronics/Motors", "Electronics/Motor controllers", "Electronics/Sensors", "Electronics/Power and control",
        "Motion/Gearboxes", "Motion/Swerve", "Motion/Wheels", "Motion/Sprockets and chain", "Motion/Pulleys and belts",
        "Motion/Gears", "Motion/Bearings", "Motion/Shafts and hubs",
        "Structure/Tube and channel", "Structure/Brackets and gussets",
        "Hardware/Screws", "Hardware/Nuts and washers", "Hardware/Rivets", "Hardware/Standoffs and spacers",
        "Hardware/Shaft collars", "Hardware/Bearings", "Other",
    ];

    [GeneratedRegex(@"^(?<year>\d{4})/(?<kind>Field|KoP)/", RegexOptions.IgnoreCase)]
    private static partial Regex FieldPath();

    [GeneratedRegex(@"Source: (?<url>https://\S+?)\.?(\s|$)")]
    private static partial Regex SourceNote();

    // Group and category for a path, or null when the file is not in the library.
    public static (string Group, string Category)? Place(string path, string root, string? name)
    {
        var field = FieldPath().Match(path);
        if (field.Success) return (FieldGroup, field.Groups["year"].Value + " " + (field.Groups["kind"].Value.ToLowerInvariant() == "kop" ? "KoP" : "Field"));
        var prefix = root.Trim('/') + "/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = path[prefix.Length..].Split('/');
        if (parts.Length < 2) return ("Other", "Other");
        var group = parts[0];
        if (parts.Length > 2) return (group, parts[1]);
        var category = Guess(group, name ?? parts[^1]);
        // Old gearbox and swerve parts sit in Electronics. Show them with the other motion parts.
        if (category is "Gearboxes" or "Swerve" or "Wheels") group = "Motion";
        return (group, category);
    }

    // Older parts sit straight in a group folder, so pick a category from the name.
    public static string Guess(string group, string name)
    {
        bool Has(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (group.Equals("Hardware", StringComparison.OrdinalIgnoreCase))
        {
            if (Has("screw", "bolt")) return "Screws";
            if (Has("nut", "washer")) return "Nuts and washers";
            if (Has("rivet")) return "Rivets";
            if (Has("bearing")) return "Bearings";
            if (Has("collar")) return "Shaft collars";
            if (Has("standoff", "spacer")) return "Standoffs and spacers";
            return "Other hardware";
        }
        if (!group.Equals("Electronics", StringComparison.OrdinalIgnoreCase) && !group.Equals("Motion", StringComparison.OrdinalIgnoreCase))
            return group;
        if (Has("swerve")) return "Swerve";
        if (Has("planetary", "gearbox")) return "Gearboxes";
        if (Has("motor", "neo", "kraken", "falcon", "vortex")) return "Motors";
        return group;
    }

    public static string? Text(JsonElement props, string name) =>
        props.ValueKind == JsonValueKind.Object && props.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

    public static string? Source(JsonElement props)
    {
        var url = Text(props, "Source");
        if (url == null && Text(props, "Notes") is { } notes && SourceNote().Match(notes) is { Success: true } m) url = m.Groups["url"].Value;
        return url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.ToString() : null;
    }

    public static string LibraryRoot(JsonElement? settings)
    {
        if (settings is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("subsystems", out var subs) && subs.ValueKind == JsonValueKind.Array)
            foreach (var sub in subs.EnumerateArray())
                if (sub.TryGetProperty("name", out var n) && n.GetString() == "Library" &&
                    sub.TryGetProperty("folder", out var f) && f.GetString() is { Length: > 0 } folder) return folder.Trim('/');
        return "Library";
    }

    public static List<LibraryItem> Build(IEnumerable<PdmFile> files, string root, IReadOnlyDictionary<long, string?> previews) =>
        files.Where(f => !f.Deleted && (f.Kind == "part" || f.Kind == "assembly"))
            .Select(f => (f, place: Place(f.Path, root, f.Description ?? f.Name)))
            .Where(x => x.place != null)
            .Select(x =>
            {
                var p = x.f.Properties.RootElement;
                return new LibraryItem(QueryService.Summary(x.f), x.place!.Value.Group, x.place.Value.Category,
                    Text(p, "Name"), Text(p, "Vendor"), Text(p, "Vendor PN"), Text(p, "Material"), Source(p),
                    x.f.LatestVersionId is long id ? previews.GetValueOrDefault(id) : null);
            })
            .OrderBy(i => i.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Name ?? i.File.Description ?? i.File.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
}

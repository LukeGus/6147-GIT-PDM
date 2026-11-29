using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Frc6147.Pdm.Core.Vault
{
    // A data card changed on the website is only in the meta file. At check out the add-in copies it into the
    // SOLIDWORKS file, so the next check in from SOLIDWORKS keeps it.
    public static class WebCardSync
    {
        // Line the portal adds to website check ins.
        public const string Trailer = "Pdm-Source: web";

        // File level values to write: user fields, plus Revision and State that a website release sets. Null removes one.
        public static Dictionary<string, string> Diff(VaultRules rules, string vaultPath, JsonObject meta, IDictionary<string, string> fileProps)
        {
            var kind = VaultPaths.Kind(vaultPath);
            var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (meta["properties"] is JsonObject o)
                foreach (var kv in o)
                    if (kv.Value is JsonValue v) want[kv.Key] = v.ToString();
            var have = new Dictionary<string, string>(fileProps ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in rules.Properties.Where(p => p.Level == "file" && p.AppliesTo.Contains(kind) &&
                                                          (p.FilledBy == "user" || p.Name == "Revision" || p.Name == "State")))
            {
                want.TryGetValue(p.Name, out var w);
                have.TryGetValue(p.Name, out var h);
                if (string.IsNullOrWhiteSpace(w)) w = null;
                if (string.IsNullOrWhiteSpace(h)) h = null;
                if (w != h) changes[p.Name] = w;
            }
            return changes;
        }

        // Part configurations whose material on the card (set on the website) differs from the SOLIDWORKS material.
        public static Dictionary<string, string> MaterialDiff(string vaultPath, JsonObject meta, CadInfo info)
        {
            var changes = new Dictionary<string, string>();
            if (VaultPaths.Kind(vaultPath) != "part" || info == null || !(meta["configurations"] is JsonArray configs)) return changes;
            foreach (var c in configs.OfType<JsonObject>())
            {
                var name = c["name"]?.ToString() ?? "";
                var want = (c["properties"] as JsonObject)?["Material"]?.ToString();
                if (string.IsNullOrWhiteSpace(want)) continue;
                var have = info.Configurations.FirstOrDefault(x => x.Name == name);
                if (have != null && have.Material != want) changes[name] = want;
            }
            return changes;
        }

        // Configurations whose weight was typed on the website, or set back to the material, and SOLIDWORKS differs.
        public static Dictionary<string, double?> MassDiff(string vaultPath, JsonObject meta, CadInfo info)
        {
            var changes = new Dictionary<string, double?>();
            var kind = VaultPaths.Kind(vaultPath);
            if (kind == "drawing" || info == null || !(meta["configurations"] is JsonArray configs)) return changes;
            foreach (var c in configs.OfType<JsonObject>())
            {
                var name = c["name"]?.ToString() ?? "";
                var have = info.Configurations.FirstOrDefault(x => x.Name == name);
                if (have == null) continue;
                var measured = (c["properties"] as JsonObject)?["Mass source"]?.ToString() == "Measured";
                double? kg = c["mass"] is JsonValue v && v.TryGetValue<double>(out var d) && d > 0 ? d : (double?)null;
                if (measured && kg.HasValue && (!have.MeasuredMass || !have.Mass.HasValue || Math.Abs(have.Mass.Value - kg.Value) > 1e-6))
                    changes[name] = kg;
                else if (!measured && have.MeasuredMass)
                    changes[name] = null;
            }
            return changes;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Frc6147.Pdm.Core.Vault
{
    // Writes .pdm/meta/<vault path>.json (format in docs/vault-format.md) and checks it with the vault's schema.
    public static class MetaFile
    {
        public static JsonObject Build(string vaultPath, string number, int swVersion, CadInfo info, string vaultRoot,
            Func<string, string> canonicalPath = null)
        {
            var kind = VaultPaths.Kind(vaultPath);
            var o = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["path"] = vaultPath,
                ["number"] = string.IsNullOrWhiteSpace(number) ? null : JsonValue.Create(number),
                ["kind"] = kind,
                ["swVersion"] = swVersion,
                ["properties"] = Props(info?.Properties),
            };
            var configs = new JsonArray();
            if (kind != "drawing" && info != null)
                foreach (var c in info.Configurations)
                {
                    var co = new JsonObject { ["name"] = c.Name, ["properties"] = Props(c.Properties) };
                    if (c.Mass.HasValue && c.Mass >= 0) co["mass"] = Num(c.Mass.Value);
                    if (!string.IsNullOrWhiteSpace(c.Material)) co["material"] = c.Material;
                    configs.Add(co);
                }
            o["configurations"] = configs;
            var refs = new JsonArray();
            if (info != null)
                foreach (var r in info.References)
                {
                    var vp = VaultPaths.ToVault(vaultRoot, r.FullPath);
                    if (vp == null) continue;
                    var ro = new JsonObject { ["path"] = canonicalPath == null ? vp : canonicalPath(vp) };
                    if (!string.IsNullOrWhiteSpace(r.Configuration)) ro["configuration"] = r.Configuration;
                    if (kind == "assembly" && r.Quantity.HasValue && r.Quantity > 0) ro["quantity"] = r.Quantity.Value;
                    refs.Add(ro);
                }
            o["references"] = refs;
            if (info?.Mass != null && info.Mass >= 0) o["mass"] = Num(info.Mass.Value);
            if (!string.IsNullOrWhiteSpace(info?.Material)) o["material"] = info.Material;
            return o;
        }

        // Decimal, so .NET Framework writes 0.084 and not 0.084000000000000005.
        private static JsonNode Num(double v) => JsonValue.Create((decimal)Math.Round(v, 6));

        private static JsonObject Props(Dictionary<string, string> p)
        {
            var o = new JsonObject();
            if (p == null) return o;
            foreach (var kv in p.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)) o[kv.Key] = kv.Value ?? "";
            return o;
        }

        public static string ToText(JsonObject o) =>
            o.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
                .Replace("\r\n", "\n") + "\n";

        // Writes the file with LF endings. Returns the problem as text, or null when it matches the schema.
        public static string Write(string vaultRoot, string vaultPath, JsonObject meta)
        {
            var problem = Check(vaultRoot, vaultPath, meta);
            if (problem != null) return problem;
            var full = VaultPaths.ToFull(vaultRoot, VaultPaths.MetaFor(vaultPath));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, ToText(meta), new UTF8Encoding(false));
            return null;
        }

        public static string Check(string vaultRoot, string vaultPath, JsonObject meta)
        {
            var schemaFile = Path.Combine(vaultRoot, ".pdm", "schema", "meta.schema.json");
            if (File.Exists(schemaFile))
            {
                var schema = JsonSchema.FromText(File.ReadAllText(schemaFile), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
                using (var doc = JsonDocument.Parse(meta.ToJsonString()))
                {
                    var r = schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
                    if (!r.IsValid)
                    {
                        var first = r.Details?.Where(d => d.Errors != null && d.Errors.Count > 0)
                            .Select(d => d.InstanceLocation + ": " + d.Errors.Values.First()).FirstOrDefault();
                        return VaultPaths.FileName(vaultPath) + ": the data card file does not match the vault rules" +
                               (first == null ? "." : " (" + first + ").");
                    }
                }
            }
            if ((string)meta["path"] != vaultPath) return "The data card file has the wrong path.";
            return null;
        }

        public static JsonObject Read(string vaultRoot, string vaultPath)
        {
            var full = VaultPaths.ToFull(vaultRoot, VaultPaths.MetaFor(vaultPath));
            if (!File.Exists(full)) return null;
            try { return JsonNode.Parse(File.ReadAllText(full)) as JsonObject; }
            catch (JsonException) { return null; }
        }
    }
}

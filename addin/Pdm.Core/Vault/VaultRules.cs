using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Json.Schema;

namespace Frc6147.Pdm.Core.Vault
{
    // The parts of .pdm/settings.json the add-in uses.
    public sealed class VaultRules
    {
        public int Team { get; set; }
        public int Season { get; set; }
        public RevisionRule Revisions { get; set; } = new RevisionRule();
        public sealed class RevisionRule
        {
            public string First { get; set; } = "A";
            public List<string> Skip { get; set; } = new List<string>();
            public string Next(string previous)
            {
                if (string.IsNullOrEmpty(previous)) return First;
                var allowed = "ABCDEFGHIJKLMNOPQRSTUVWXYZ".Where(c => !Skip.Contains(c.ToString())).ToArray();
                var letters = previous.ToCharArray();
                for (var i = letters.Length - 1; i >= 0; i--)
                {
                    var index = Array.IndexOf(allowed, letters[i]);
                    if (index < 0) throw new PdmException("Unknown revision " + previous + ".");
                    letters[i] = allowed[(index + 1) % allowed.Length];
                    if (index + 1 < allowed.Length) return new string(letters);
                }
                return allowed[0] + new string(letters);
            }
        }
        public int SwVersion { get; set; }
        public List<Subsystem> Subsystems { get; set; } = new List<Subsystem>();
        public NumberingRule Numbering { get; set; } = new NumberingRule();
        public List<PropertyRule> Properties { get; set; } = new List<PropertyRule>();
        public Dictionary<string, List<string>> Lists { get; set; } = new Dictionary<string, List<string>>();

        public sealed class Subsystem
        {
            public string Code { get; set; } = "";
            public string Name { get; set; } = "";
            public string Folder { get; set; } = "";
        }

        public sealed class NumberingRule
        {
            public string Format { get; set; } = "{team}-{yy}-{sub}-{seq4}";
        }

        public sealed class PropertyRule
        {
            public string Name { get; set; } = "";
            public string Type { get; set; } = "text";
            public string Level { get; set; } = "file";
            public List<string> AppliesTo { get; set; } = new List<string>();
            public string FilledBy { get; set; } = "user";
            public bool RequiredAtCheckIn { get; set; }
            public bool RequiredAtRelease { get; set; }
            public string RequiredForReleaseProcess { get; set; }
            public string List { get; set; }
        }

        public const string SettingsPath = ".pdm/settings.json";

        public static VaultRules Load(string vaultRoot)
        {
            var f = Path.Combine(vaultRoot, ".pdm", "settings.json");
            if (!File.Exists(f)) throw new PdmException("The vault has no settings file (.pdm/settings.json). Tell an admin.");
            try
            {
                var text = File.ReadAllText(f);
                var schemaPath = Path.Combine(vaultRoot, ".pdm", "schema", "settings.schema.json");
                if (!File.Exists(schemaPath)) throw new PdmException("The vault settings schema is missing. Tell an admin.");
                var schema = JsonSchema.FromText(File.ReadAllText(schemaPath), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
                using (var doc = JsonDocument.Parse(text))
                {
                    if (!schema.Evaluate(doc.RootElement).IsValid) throw new PdmException("The vault settings do not match the schema. Tell an admin.");
                    var rev = doc.RootElement.GetProperty("revisions");
                    if (rev.GetProperty("skip").EnumerateArray().Any(letter => letter.GetString() == rev.GetProperty("first").GetString()))
                        throw new PdmException("The vault skips its first revision. Tell an admin.");
                }
                var rules = JsonSerializer.Deserialize<VaultRules>(text, PdmSettings.Json);
                bool Duplicates(IEnumerable<string> names) => names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
                if (Duplicates(rules.Subsystems.Select(s => s.Code)) || Duplicates(rules.Subsystems.Select(s => s.Folder)) ||
                    Duplicates(rules.Properties.Select(p => p.Name))) throw new PdmException("The vault settings repeat a subsystem or field. Tell an admin.");
                foreach (var s in rules.Subsystems)
                {
                    var folder = VaultPaths.ToFull(vaultRoot, s.Folder);
                    if (VaultPaths.ToVault(vaultRoot, folder) != s.Folder || !Directory.Exists(folder))
                        throw new PdmException("Missing subsystem folder: " + s.Folder);
                }
                foreach (var p in rules.Properties.Where(p => p.Type == "list"))
                    if (p.List == null || !rules.Lists.ContainsKey(p.List)) throw new PdmException("Missing choices for " + p.Name + ".");
                return rules;
            }
            catch (JsonException ex) { throw new PdmException("The vault settings file is broken. Tell an admin.", ex); }
        }

        // Part number pattern from numbering.format, for example ^6147-\d{2}-[A-Z]{2}-\d{4}
        public Regex NumberRegex()
        {
            var f = Regex.Escape(Numbering.Format ?? "")
                .Replace(Regex.Escape("{team}"), Team.ToString())
                .Replace(Regex.Escape("{yy}"), @"\d{2}")
                .Replace(Regex.Escape("{sub}"), "[A-Z]{2}")
                .Replace(Regex.Escape("{seq4}"), @"\d{4}");
            return new Regex("^" + f, RegexOptions.CultureInvariant);
        }

        public string NumberFromName(string fileName)
        {
            var m = NumberRegex().Match(fileName ?? "");
            return m.Success ? m.Value : null;
        }

        public Subsystem SubsystemFor(string vaultPath) =>
            Subsystems.Where(s => vaultPath.StartsWith(s.Folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.Folder.Length).FirstOrDefault();
    }

    // Data card rules at check in: fill what the add-in owns, then check required fields and the number.
    public static class DataCard
    {
        public static Dictionary<string, string> Fill(VaultRules rules, string vaultPath, IDictionary<string, string> props, string userName)
        {
            var fills = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var kind = VaultPaths.Kind(vaultPath);
            bool Has(string n) => rules.Properties.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && p.AppliesTo.Contains(kind));
            bool Empty(string n) => !props.TryGetValue(n, out var v) || string.IsNullOrWhiteSpace(v);

            var name = Path.GetFileNameWithoutExtension(VaultPaths.FileName(vaultPath));
            var number = rules.NumberFromName(name);
            if (Has("Number") && Empty("Number") && number != null) fills["Number"] = number;
            if (Has("Name") && Empty("Name"))
            {
                // Files made before the rename keep their text in Description.
                var rest = props.TryGetValue("Description", out var old) && !string.IsNullOrWhiteSpace(old) ? old.Trim()
                    : number == null ? name : name.Substring(number.Length).Trim(' ', '-', '_');
                if (rest.Length > 0) fills["Name"] = rest;
            }
            if (Has("Designer") && Empty("Designer") && !string.IsNullOrWhiteSpace(userName)) fills["Designer"] = userName;
            if (Has("Subsystem") && Empty("Subsystem"))
            {
                var sub = rules.SubsystemFor(vaultPath)?.Code;
                if (sub == null && number != null)
                {
                    var parts = number.Split('-');
                    var code = parts.FirstOrDefault(p => Regex.IsMatch(p, "^[A-Z]{2}$"));
                    if (code != null && rules.Subsystems.Any(s => s.Code == code)) sub = code;
                }
                if (sub == null && vaultPath.StartsWith("Library/", StringComparison.OrdinalIgnoreCase)) sub = "Library";
                if (sub != null) fills["Subsystem"] = sub;
            }
            return fills;
        }

        public static List<string> Check(VaultRules rules, string vaultPath, IDictionary<string, string> fileProps,
            IList<KeyValuePair<string, IDictionary<string, string>>> configs, bool release = false)
        {
            var problems = new List<string>();
            var kind = VaultPaths.Kind(vaultPath);
            var file = VaultPaths.FileName(vaultPath);
            foreach (var p in rules.Properties.Where(p => (p.RequiredAtCheckIn || release && p.RequiredAtRelease) && p.AppliesTo.Contains(kind)))
            {
                if (p.Level == "configuration" && kind != "drawing")
                {
                    foreach (var c in ReleaseRequirements.WithFileFallback(fileProps, configs))
                        if ((!c.Value.TryGetValue(p.Name, out var cv) || string.IsNullOrWhiteSpace(cv)) &&
                            (!fileProps.TryGetValue(p.Name, out var fv) || string.IsNullOrWhiteSpace(fv)))
                            problems.Add(file + ": fill in " + p.Name +
                                (c.Key.Length == 0 ? "." : " for configuration " + c.Key + "."));
                }
                else if (!fileProps.TryGetValue(p.Name, out var v) || string.IsNullOrWhiteSpace(v))
                {
                    if (p.Name == "Number")
                        problems.Add(file + ": the file name must start with a part number, like " + Example(rules) +
                                     ". Use New file in the 6147 tab to create a numbered file.");
                    else if (p.Name == "Subsystem" && rules.SubsystemFor(vaultPath) == null && !vaultPath.StartsWith("Library/", StringComparison.OrdinalIgnoreCase))
                        problems.Add(file + ": this folder is not a subsystem folder, so the file has no subsystem. Save it in one of these: " +
                                     string.Join(", ", rules.Subsystems.Select(s => s.Folder)) + ".");
                    else
                        problems.Add(file + ": fill in " + p.Name + ".");
                }
            }
            if (release)
                problems.AddRange(ReleaseRequirements.Missing(
                    rules.Properties.Where(p => p.AppliesTo.Contains(kind) && p.RequiredForReleaseProcess != null)
                        .Select(p => (p.Name, p.RequiredForReleaseProcess, p.Level == "configuration")),
                    fileProps, configs).Select(issue => file + ": " + issue));
            if (fileProps.TryGetValue("Number", out var num) && !string.IsNullOrWhiteSpace(num))
            {
                if (!rules.NumberRegex().IsMatch(num) || rules.NumberRegex().Match(num).Length != num.Length)
                    problems.Add(file + ": the number " + num + " does not look like " + Example(rules) + ".");
                else if (!file.StartsWith(num, StringComparison.OrdinalIgnoreCase))
                    problems.Add(file + ": the file name must start with its number " + num + ".");
            }
            return problems;
        }

        private static string Example(VaultRules r) =>
            (r.Numbering.Format ?? "").Replace("{team}", r.Team.ToString()).Replace("{yy}", (r.Season % 100).ToString("00"))
                .Replace("{sub}", "DT").Replace("{seq4}", "0104");
    }
}

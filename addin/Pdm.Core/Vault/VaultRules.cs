using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Frc6147.Pdm.Core.Vault
{
    // The parts of .pdm/settings.json the add-in uses.
    public sealed class VaultRules
    {
        public int Team { get; set; }
        public int Season { get; set; }
        public int SwVersion { get; set; }
        public List<Subsystem> Subsystems { get; set; } = new List<Subsystem>();
        public NumberingRule Numbering { get; set; } = new NumberingRule();
        public List<PropertyRule> Properties { get; set; } = new List<PropertyRule>();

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
        }

        public const string SettingsPath = ".pdm/settings.json";

        public static VaultRules Load(string vaultRoot)
        {
            var f = Path.Combine(vaultRoot, ".pdm", "settings.json");
            if (!File.Exists(f)) throw new PdmException("The vault has no settings file (.pdm/settings.json). Tell an admin.");
            try { return JsonSerializer.Deserialize<VaultRules>(File.ReadAllText(f), PdmSettings.Json); }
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
            if (Has("Description") && Empty("Description"))
            {
                var rest = number == null ? name : name.Substring(number.Length).Trim(' ', '-', '_');
                if (rest.Length > 0) fills["Description"] = rest;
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
            IList<KeyValuePair<string, IDictionary<string, string>>> configs)
        {
            var problems = new List<string>();
            var kind = VaultPaths.Kind(vaultPath);
            var file = VaultPaths.FileName(vaultPath);
            foreach (var p in rules.Properties.Where(p => p.RequiredAtCheckIn && p.AppliesTo.Contains(kind)))
            {
                if (p.Level == "configuration" && kind != "drawing")
                {
                    foreach (var c in configs ?? new List<KeyValuePair<string, IDictionary<string, string>>>())
                        if ((!c.Value.TryGetValue(p.Name, out var cv) || string.IsNullOrWhiteSpace(cv)) &&
                            (!fileProps.TryGetValue(p.Name, out var fv) || string.IsNullOrWhiteSpace(fv)))
                            problems.Add(file + ": fill in " + p.Name + " for configuration " + c.Key + ".");
                }
                else if (!fileProps.TryGetValue(p.Name, out var v) || string.IsNullOrWhiteSpace(v))
                {
                    if (p.Name == "Number")
                        problems.Add(file + ": the file name must start with a part number, like " + Example(rules) +
                                     ". Get one on the portal's New number page, then use File, Save As to give the file that name.");
                    else if (p.Name == "Subsystem" && rules.SubsystemFor(vaultPath) == null && !vaultPath.StartsWith("Library/", StringComparison.OrdinalIgnoreCase))
                        problems.Add(file + ": this folder is not a subsystem folder, so the file has no subsystem. Save it in one of these: " +
                                     string.Join(", ", rules.Subsystems.Select(s => s.Folder)) + ".");
                    else
                        problems.Add(file + ": fill in " + p.Name + ".");
                }
            }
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Frc6147.Pdm.Core;
using Microsoft.Win32;

namespace Frc6147.Pdm.Windows
{
    internal static class SolidWorksSettings
    {
        private static readonly string[] LocationNames =
        {
            "Document Template Folders", "Sheet Format Folders", "Material Database Folders",
            "Custom Property Folders", "Document Folders", "BOM Template Folders"
        };

        private static string KeyPath(PdmSettings settings) =>
            @"Software\SolidWorks\SOLIDWORKS " + settings.SolidWorksYear + @"\ExtReferences";
        private static string StatePath(PdmSettings settings) =>
            Path.Combine(settings.InstallPath, "solidworks-settings.json");

        private sealed class Snapshot
        {
            public bool Paused { get; set; }
            public string AppliedVault { get; set; }
            public string AppliedTemplates { get; set; }
            public bool SavedBomLocation { get; set; }
            public bool UsesSinglePropertyFolder { get; set; }
            public Dictionary<string, SavedValue> Values { get; set; } = new Dictionary<string, SavedValue>();
        }

        private sealed class SavedValue
        {
            public RegistryValueKind Kind { get; set; }
            public string Text { get; set; }
            public int Number { get; set; }
        }

        public static void Apply(PdmSettings settings, string vault, bool force = false,
            Action<string[], bool> applyInSolidWorks = null)
        {
            var statePath = StatePath(settings);
            var state = Read(statePath);
            var templates = Path.Combine(vault, settings.TemplatesDir);
            if (!force && (state?.Paused == true ||
                (state?.UsesSinglePropertyFolder == true &&
                    string.Equals(state.AppliedVault, vault, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(state.AppliedTemplates, templates, StringComparison.OrdinalIgnoreCase)))) return;
            if (vault.Contains(";")) throw new PdmException("Use a vault path without a semicolon.");
            Directory.CreateDirectory(templates);
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath(settings)))
            {
                if (state == null || state.Paused)
                {
                    state = new Snapshot();
                    foreach (var name in LocationNames.Concat(new[] { "Use Search Rules" }))
                    {
                        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (value == null) continue;
                        if (!(value is string) && !(value is int))
                            throw new PdmException("SOLIDWORKS has an unexpected setting for " + name + ".");
                        state.Values[name] = new SavedValue
                        {
                            Kind = key.GetValueKind(name), Text = value as string, Number = value is int number ? number : 0
                        };
                    }
                    Save(statePath, state);
                }
                if (!state.SavedBomLocation)
                {
                    const string name = "BOM Template Folders";
                    if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string oldBom)
                        state.Values[name] = new SavedValue { Kind = key.GetValueKind(name), Text = oldBom };
                    state.SavedBomLocation = true;
                    Save(statePath, state);
                }

                var paths = LocationNames.Select(name =>
                {
                    if (name == "Custom Property Folders") return templates;
                    return Prepend(name == "Document Folders" ? vault : templates,
                        state.Values.TryGetValue(name, out var old) ? old.Text : null);
                }).ToArray();
                applyInSolidWorks?.Invoke(paths, true);
                for (int i = 0; i < paths.Length; i++)
                    key.SetValue(LocationNames[i], paths[i], RegistryValueKind.String);
                key.SetValue("Use Search Rules", 1, RegistryValueKind.DWord);
                state.AppliedVault = vault;
                state.AppliedTemplates = templates;
                state.UsesSinglePropertyFolder = true;
                Save(statePath, state);
            }
        }

        public static void Reset(PdmSettings settings)
        {
            var path = StatePath(settings);
            var state = Read(path);
            if (state == null || state.Paused) return;
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath(settings)))
            {
                foreach (var name in LocationNames.Concat(new[] { "Use Search Rules" }))
                {
                    if (name == "BOM Template Folders" && !state.SavedBomLocation) continue;
                    if (!state.Values.TryGetValue(name, out var value)) key.DeleteValue(name, false);
                    else key.SetValue(name, value.Text == null ? (object)value.Number : value.Text, value.Kind);
                }
            }
            state.Paused = true;
            Save(path, state);
        }

        private static Snapshot Read(string path) =>
            File.Exists(path) ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), PdmSettings.Json) : null;

        private static void Save(string path, Snapshot snapshot)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot, PdmSettings.Json));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        private static string Prepend(string folder, string list) =>
            string.Join(";", new[] { folder }.Concat((list ?? "").Split(';').Where(p =>
                p.Length > 0 && !string.Equals(p.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))));
    }
}

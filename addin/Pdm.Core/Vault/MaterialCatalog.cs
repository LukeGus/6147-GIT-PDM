#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed class MaterialProfile
    {
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "stock";
        public double DensityKgM3 { get; set; }
        public string? Filament { get; set; }
        public string? PrintSettings { get; set; }
        public string? Notes { get; set; }
        public double? SampleGrams { get; set; }
        public double? SampleCm3 { get; set; }
    }

    public static class MaterialCatalog
    {
        public const string VaultPath = ".pdm/materials.json";
        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };

        public static List<MaterialProfile> Parse(string json) =>
            JsonSerializer.Deserialize<List<MaterialProfile>>(json, Json) ?? new List<MaterialProfile>();

        public static List<MaterialProfile> Load(string root)
        {
            if (string.IsNullOrEmpty(root)) return new List<MaterialProfile>();
            var path = Path.Combine(root, VaultPath);
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : new List<MaterialProfile>();
        }

        public static bool Positive(double value) => value > 0 && !double.IsInfinity(value) && !double.IsNaN(value);

        public static string? Validate(IList<MaterialProfile>? profiles)
        {
            if (profiles == null || profiles.Count == 0 || profiles.Count > 500) return "Keep 1 to 500 material profiles.";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in profiles)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim() != p.Name || p.Name.Length > 80 ||
                    p.Name.Any(char.IsControl) || !names.Add(p.Name))
                    return "Enter unique material names of up to 80 characters.";
                if (p.Kind != "stock" && p.Kind != "print") return "Select stock or 3D print.";
                if (p.Kind == "print" && (string.IsNullOrWhiteSpace(p.Filament) || string.IsNullOrWhiteSpace(p.PrintSettings)))
                    return "Enter filament and printer settings for " + p.Name + ".";
                if ((p.Filament?.Length ?? 0) > 120 || (p.PrintSettings?.Length ?? 0) > 1000 || (p.Notes?.Length ?? 0) > 1000)
                    return "Shorten the material details for " + p.Name + ".";
                if (p.SampleGrams.HasValue || p.SampleCm3.HasValue)
                {
                    var grams = p.SampleGrams.GetValueOrDefault();
                    var volume = p.SampleCm3.GetValueOrDefault();
                    if (p.Kind != "print" || !Positive(grams) || !Positive(volume))
                        return "Enter a positive sample mass and model volume for " + p.Name + ".";
                    p.DensityKgM3 = grams / volume * 1000;
                }
                if (!Positive(p.DensityKgM3) || p.DensityKgM3 > 100000)
                    return "Enter a valid density in kg/m3 for " + p.Name + ".";
            }
            return null;
        }
    }
}

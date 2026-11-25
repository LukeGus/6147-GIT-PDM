using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Frc6147.Pdm.Core.Vault
{
    public static class FolderRules
    {
        public static bool CanCreateIn(string path)
        {
            var segments = (path ?? "").Split('/');
            return segments.Length >= 2 && Regex.IsMatch(segments[0], "^20[0-9]{2}$") &&
                new[] { "Robot", "Field", "KoP", "Offseason" }.Contains(segments[1], StringComparer.OrdinalIgnoreCase) &&
                segments.All(ValidName);
        }

        public static bool ValidName(string name) =>
            !string.IsNullOrWhiteSpace(name) && name.Length <= 120 && name == name.Trim() &&
            name[0] != '.' && name[name.Length - 1] != '.' &&
            !name.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c)) &&
            !Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[1-9???]|LPT[1-9???])$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

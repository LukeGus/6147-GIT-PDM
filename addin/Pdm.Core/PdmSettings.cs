using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frc6147.Pdm.Core
{
    // Server and vault values, from pdm.settings.json next to the DLL. Build-Addin.ps1 writes it from config.
    public sealed class PdmSettings
    {
        public string GiteaUrl { get; set; } = "";
        public string PortalUrl { get; set; } = "";
        public string UpdateUrl { get; set; } = "";
        public string UpdateCaSha256 { get; set; } = "";
        // True for installer builds. Dev builds skip updates and the SOLIDWORKS file locations.
        public bool Released { get; set; }
        public string InstallDir { get; set; } = "";
        public string TemplatesDir { get; set; } = "";
        public string TemplatesRelease { get; set; } = "";
        public string LibraryDir { get; set; } = "Library";
        public int LibraryMaxPartMb { get; set; } = 25;
        public int LibraryMaxModuleMb { get; set; } = 50;
        public int LibraryMaxDownloadMb { get; set; } = 125;
        public int SolidWorksYear { get; set; }

        [JsonIgnore]
        public string InstallPath => PdmPaths.Expand(InstallDir);
        public string Org { get; set; } = "";
        public string Repo { get; set; } = "";
        public string Branch { get; set; } = "main";
        public string VaultPath { get; set; } = "";
        public string VaultFallback { get; set; } = "";
        public int LfsConcurrentTransfers { get; set; } = 4;
        public int LfsMaxRetries { get; set; } = 20;
        public int LfsPruneDays { get; set; } = 7;
        // Biggest file the server takes (Cloudflare stops uploads over 100 MB). 0 means no limit.
        public int MaxFileMb { get; set; }
        public string LogDir { get; set; } = "";
        public int LogKeepDays { get; set; } = 14;
        public string UserEmailDomain { get; set; } = "pdm.invalid";
        public int TeamNumber { get; set; }
        public string ArchiveDir { get; set; } = "Archive";

        [JsonIgnore]
        public string RepoUrl => GiteaUrl.TrimEnd('/') + "/" + Org + "/" + Repo + ".git";

        [JsonIgnore]
        public string GiteaHost => new Uri(GiteaUrl).Authority;

        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public const string FileName = "pdm.settings.json";

        public static PdmSettings Load(string path)
        {
            if (!File.Exists(path)) throw new PdmException("The add-in settings file is missing (" + path + "). Reinstall the add-in.");
            var s = JsonSerializer.Deserialize<PdmSettings>(File.ReadAllText(path), Json);
            if (s == null || string.IsNullOrEmpty(s.GiteaUrl) || string.IsNullOrEmpty(s.PortalUrl) || string.IsNullOrEmpty(s.Repo))
                throw new PdmException("The add-in settings file is not complete (" + path + "). Reinstall the add-in.");
            return s;
        }

        // pdm.settings.json next to this DLL, or PDM_SETTINGS for tests.
        public static PdmSettings LoadDefault()
        {
            var env = System.Environment.GetEnvironmentVariable("PDM_SETTINGS");
            return Load(string.IsNullOrEmpty(env) ? Path.Combine(PdmPaths.AddinDir, FileName) : env);
        }
    }

    // A failure we can explain to a student. Message is plain words, safe to show.
    public class PdmException : Exception
    {
        public PdmException(string message) : base(message) { }
        public PdmException(string message, Exception inner) : base(message, inner) { }
    }
}

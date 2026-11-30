using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Frc6147.Pdm.Core.Vault
{
    // What this person picked on this PC: where the vault is, which folders download, last prune.
    public sealed class ProfileState
    {
        public string VaultPath { get; set; }
        public List<string> Folders { get; set; } = new List<string>();
        public DateTimeOffset? LastPrune { get; set; }
        // Library parts this person inserted last, newest first.
        public List<string> RecentLibrary { get; set; } = new List<string>();
        // Folders left open in the pane tree. Null until the pane saves them once.
        public List<string> OpenFolders { get; set; }
        // The season whose folders the pane opened by itself, so a new season opens again.
        public int? OpenFoldersSeason { get; set; }

        public void AddRecentLibrary(string path, int keep = 8)
        {
            RecentLibrary.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            RecentLibrary.Insert(0, path);
            if (RecentLibrary.Count > keep) RecentLibrary.RemoveRange(keep, RecentLibrary.Count - keep);
        }

        public static string FileIn(string dataDir) => Path.Combine(dataDir, "profile.json");

        public static ProfileState Load(string dataDir)
        {
            var f = FileIn(dataDir);
            if (!File.Exists(f)) return new ProfileState();
            try { return JsonSerializer.Deserialize<ProfileState>(File.ReadAllText(f), PdmSettings.Json) ?? new ProfileState(); }
            catch (JsonException) { return new ProfileState(); }
        }

        public void Save(string dataDir)
        {
            var f = FileIn(dataDir);
            File.WriteAllText(f + ".tmp", JsonSerializer.Serialize(this, PdmSettings.Json));
            if (File.Exists(f)) File.Delete(f);
            File.Move(f + ".tmp", f);
        }
    }
}

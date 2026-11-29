using System.Collections.Generic;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed class CadReference
    {
        public string FullPath { get; set; } = "";
        public string Configuration { get; set; }
        public int? Quantity { get; set; }
    }

    public sealed class CadConfiguration
    {
        public string Name { get; set; } = "";
        public Dictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();
        public double? Mass { get; set; }
        public string Material { get; set; }
        public double? VolumeCm3 { get; set; }
        public bool MeasuredMass { get; set; }
    }

    // What SOLIDWORKS knows about one file, read at check in.
    public sealed class CadInfo
    {
        public int SwVersion { get; set; }
        public Dictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();
        public List<CadConfiguration> Configurations { get; set; } = new List<CadConfiguration>();
        // Direct children (assembly) or shown models (drawing), for the meta file.
        public List<CadReference> References { get; set; } = new List<CadReference>();
        // Every file this one needs, all levels down, for finding new files to add.
        public List<string> AllDependencies { get; set; } = new List<string>();
        public double? Mass { get; set; }
        public string Material { get; set; }
    }

    public sealed class Previews
    {
        public string Png { get; set; }
        public string Glb { get; set; }
    }

    // The CAD program, seen from Pdm.Core. The add-in implements it with SOLIDWORKS; pdm.exe uses NoCadHost.
    // Paths are full Windows paths. Calls come from a background thread; the host moves them to its own thread.
    public interface ICadHost
    {
        // Open documents among these paths with unsaved changes (their titles).
        IList<string> UnsavedAmong(IEnumerable<string> fullPaths);

        // Git is about to replace these files. Let go of them if needed.
        void BeforeFilesChange(IEnumerable<string> fullPaths);

        // Git replaced these files. Reload the open ones.
        void AfterFilesChange(IEnumerable<string> fullPaths);

        // The files are now checked out and writable.
        void AfterCheckOut(IEnumerable<string> fullPaths);

        // The files are read-only again. Open ones without unsaved changes become read-only too.
        void AfterCheckOutEnds(IEnumerable<string> fullPaths);

        // Null when the host can't read this file.
        CadInfo Describe(string fullPath);

        void WriteProperties(string fullPath, IDictionary<string, string> fileProps);

        // Sets the SOLIDWORKS material of part configurations (configuration name to team material), then saves.
        void SetMaterials(string fullPath, IDictionary<string, string> materials);
        // Weight in kg per configuration that someone typed. Null goes back to the weight SOLIDWORKS works out.
        void SetMeasuredMasses(string fullPath, IDictionary<string, double?> masses);

        void SaveAll(IEnumerable<string> fullPaths);

        // PNG and GLB into outDir, or null.
        Previews MakePreviews(string fullPath, string outDir);

        // Check in is over. Close documents the host opened only to read them.
        void Finish();
    }

    public interface IDataCardHost
    {
        bool EditCard(string fullPath, string vaultPath, VaultRules rules, CadInfo info, string designer);
    }

    public interface ICadDependencyReader
    {
        IList<string> StoredReferences(string fullPath);
    }

    public sealed class NoCadHost : ICadHost
    {
        public IList<string> UnsavedAmong(IEnumerable<string> fullPaths) => new List<string>();
        public void BeforeFilesChange(IEnumerable<string> fullPaths) { }
        public void AfterFilesChange(IEnumerable<string> fullPaths) { }
        public void AfterCheckOut(IEnumerable<string> fullPaths) { }
        public void AfterCheckOutEnds(IEnumerable<string> fullPaths) { }
        public CadInfo Describe(string fullPath) => null;
        public void WriteProperties(string fullPath, IDictionary<string, string> fileProps) { }
        public void SetMaterials(string fullPath, IDictionary<string, string> materials) { }
        public void SetMeasuredMasses(string fullPath, IDictionary<string, double?> masses) { }
        public void SaveAll(IEnumerable<string> fullPaths) { }
        public Previews MakePreviews(string fullPath, string outDir) => null;
        public void Finish() { }
    }
}

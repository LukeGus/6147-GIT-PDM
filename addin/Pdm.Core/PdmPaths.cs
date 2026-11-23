using System;
using System.IO;

namespace Frc6147.Pdm.Core
{
    // Where things live on a PC.
    public static class PdmPaths
    {
        // Folder of the installed add-in (this DLL).
        public static string AddinDir => Path.GetDirectoryName(typeof(PdmPaths).Assembly.Location);

        // Bundled tools. PDM_TOOLS_DIR overrides for tests and dev builds.
        public static string ToolsDir
        {
            get
            {
                var env = System.Environment.GetEnvironmentVariable("PDM_TOOLS_DIR");
                return string.IsNullOrEmpty(env) ? Path.Combine(AddinDir, "tools") : env;
            }
        }

        public static string GitExe => Path.Combine(ToolsDir, "mingit", "cmd", "git.exe");
        public static string GitLfsDir => Path.Combine(ToolsDir, "git-lfs");

        // pdm.exe, which git calls as the credential helper. PDM_EXE overrides for tests.
        public static string PdmExe
        {
            get
            {
                var env = System.Environment.GetEnvironmentVariable("PDM_EXE");
                return string.IsNullOrEmpty(env) ? Path.Combine(AddinDir, "pdm.exe") : env;
            }
        }

        public static string LocalAppData => System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);

        // Per user data. A profile lets a second person use the same PC (pdm.exe --profile).
        public static string DataDir(string profile)
        {
            var root = System.Environment.GetEnvironmentVariable("PDM_DATA_DIR");
            if (string.IsNullOrEmpty(root)) root = Path.Combine(LocalAppData, "6147 PDM", "data");
            var dir = string.IsNullOrEmpty(profile) || profile == "default" ? Path.Combine(root, "default") : Path.Combine(root, Safe(profile));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string Expand(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            var p = System.Environment.ExpandEnvironmentVariables(path);
            if (p.StartsWith("~")) p = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile) + p.Substring(1);
            return p;
        }

        private static string Safe(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }
    }
}

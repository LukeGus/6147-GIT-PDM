using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Frc6147.Pdm.Core.Vault
{
    // Path rules. Vault paths use / and keep the letter case of the file on disk.
    public static class VaultPaths
    {
        public const string MetaDir = ".pdm/meta/";

        public static string ToVault(string root, string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            var r = Path.GetFullPath(root).TrimEnd('\\', '/') + "\\";
            var f = Path.GetFullPath(fullPath);
            if (!f.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return null;
            return f.Substring(r.Length).Replace('\\', '/');
        }

        public static string ToFull(string root, string vaultPath) => Path.Combine(root, vaultPath.Replace('/', '\\'));

        public static bool IsInside(string root, string fullPath) => ToVault(root, fullPath) != null;

        public static string Kind(string path)
        {
            switch (Path.GetExtension(path ?? "").ToLowerInvariant())
            {
                case ".sldprt": return "part";
                case ".sldasm": return "assembly";
                case ".slddrw": return "drawing";
                default: return "other";
            }
        }

        public static bool IsCad(string path) => Kind(path) != "other";

        public static string MetaFor(string vaultPath) => MetaDir + vaultPath + ".json";

        // Files a student never sees in the tree: our own data, Git files, folder notes.
        public static bool IsHidden(string vaultPath)
        {
            if (vaultPath.StartsWith(".pdm/", StringComparison.Ordinal) || vaultPath.StartsWith(".git", StringComparison.Ordinal)) return true;
            var name = vaultPath.Substring(vaultPath.LastIndexOf('/') + 1);
            return name.Equals("README.txt", StringComparison.OrdinalIgnoreCase) || name.StartsWith("~$", StringComparison.Ordinal) ||
                   name.StartsWith(".", StringComparison.Ordinal);
        }

        public static string FileName(string vaultPath) => vaultPath.Substring(vaultPath.LastIndexOf('/') + 1);

        public static string Folder(string vaultPath)
        {
            var i = vaultPath.LastIndexOf('/');
            return i < 0 ? "" : vaultPath.Substring(0, i);
        }

        // A small text file that stands in for an LFS file that was not downloaded.
        public static bool IsLfsPointer(string fullPath)
        {
            try
            {
                var fi = new FileInfo(fullPath);
                if (!fi.Exists || fi.Length > 1024) return false;
                var head = new byte[64];
                using (var s = fi.OpenRead())
                {
                    var n = s.Read(head, 0, head.Length);
                    return Encoding.ASCII.GetString(head, 0, n).StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal);
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Extensions marked lockable in .gitattributes, for example "*.[sS][lL][dD][pP][rR][tT] ... lockable" gives "sldprt".
        public static HashSet<string> LockableExtensions(string gitattributesText)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in (gitattributesText ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !parts.Skip(1).Contains("lockable")) continue;
                var pat = parts[0];
                if (!pat.StartsWith("*.")) continue;
                var ext = Regex.Replace(pat.Substring(2), @"\[(.)(.)\]", m => m.Groups[1].Value);
                if (Regex.IsMatch(ext, @"^[A-Za-z0-9_]+$")) set.Add(ext.ToLowerInvariant());
            }
            return set;
        }

        public static bool IsLockable(HashSet<string> exts, string path)
        {
            var e = Path.GetExtension(path ?? "");
            return e.Length > 1 && exts.Contains(e.Substring(1));
        }

        // lfs.fetchinclude value for the picked folders. Empty means everything.
        public static string FetchInclude(IEnumerable<string> folders)
        {
            var list = folders.Select(f => f.Replace('\\', '/').Trim('/')).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Any(f => f.Contains(","))) throw new PdmException("A folder name has a comma in it. Rename the folder first.");
            return string.Join(",", list.SelectMany(f => new[] { f, f + "/**" }));
        }

        public static List<string> FoldersFromFetchInclude(string value) =>
            (value ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0 && !s.EndsWith("/**"))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

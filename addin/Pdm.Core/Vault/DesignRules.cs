using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Frc6147.Pdm.Core.Vault
{
    public static class DesignRules
    {
        public static string NamedFile(string folder, string number, string description, string kind)
        {
            var ext = kind == "part" ? ".SLDPRT" : kind == "assembly" ? ".SLDASM" : kind == "drawing" ? ".SLDDRW" : null;
            if (ext == null || string.IsNullOrWhiteSpace(number)) throw new PdmException("Choose a numbered CAD model.");
            var text = (description ?? "").Trim();
            if (text.Length == 0 || text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new PdmException("Enter a description that can be used in a file name.");
            return folder.TrimEnd('/') + "/" + number + " " + text + ext;
        }

        public static void CheckMove(FileStatus s)
        {
            if (s == null) throw new PdmException("An affected file is outside the indexed vault.");
            if (s.Lock != null && !s.LockMine) throw new PdmException(s.Lock.DisplayOwner + " has " + s.Name + " checked out.");
            if (s.OutOfDate || s.PortalState == "Released" || s.Modified || s.New || s.DeletedOnServer || s.Queued)
                throw new PdmException("Check the status of " + s.Name + " before moving it.");
        }

        // Copy intermediate assemblies so each selected child stays reachable from the new top assembly.
        public static List<string> CopySet(string top, IEnumerable<string> chosen, IDictionary<string, List<string>> edges)
        {
            var requested = new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase);
            var keep = new HashSet<string>(requested, StringComparer.OrdinalIgnoreCase) { top };
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var edge in edges)
                    if (edge.Value.Any(keep.Contains) && keep.Add(edge.Key)) changed = true;
            }
            return keep.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}

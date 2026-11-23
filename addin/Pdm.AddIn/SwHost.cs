using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Frc6147.Pdm.AddIn
{
    // ICadHost with SOLIDWORKS. Pdm.Core calls in from background threads; every SOLIDWORKS call runs on its own thread.
    internal sealed class SwHost : ICadHost
    {
        private readonly SldWorks _app;
        private readonly Dispatcher _ui;
        private readonly List<string> _openedByUs = new List<string>();
        private readonly HashSet<string> _released = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public SwHost(SldWorks app, Dispatcher ui)
        {
            _app = app;
            _ui = ui;
        }

        // SOLIDWORKS 2026 is revision 34, so the year is 1992 plus the major number.
        public int Year
        {
            get
            {
                var rev = On(() => _app.RevisionNumber());
                return int.TryParse(rev.Split('.')[0], out var major) ? 1992 + major : 0;
            }
        }

        private T On<T>(Func<T> f) => _ui.CheckAccess() ? f() : _ui.Invoke(f);
        private void On(Action f) { if (_ui.CheckAccess()) f(); else _ui.Invoke(f); }

        public Dictionary<string, ModelDoc2> OpenDocs()
        {
            var map = new Dictionary<string, ModelDoc2>(StringComparer.OrdinalIgnoreCase);
            if (!(_app.GetDocuments() is object[] docs)) return map;
            foreach (var d in docs.OfType<ModelDoc2>())
            {
                var p = d.GetPathName();
                if (!string.IsNullOrEmpty(p)) map[Path.GetFullPath(p)] = d;
            }
            return map;
        }

        private static string Norm(string p) => Path.GetFullPath(p);

        public IList<string> UnsavedAmong(IEnumerable<string> fullPaths) => On(() =>
        {
            var open = OpenDocs();
            return (IList<string>)fullPaths.Select(Norm).Where(open.ContainsKey).Select(p => open[p])
                .Where(d => d.GetSaveFlag()).Select(d => d.GetTitle()).ToList();
        });

        // SOLIDWORKS holds open files. Let go of them so Git can write new versions.
        public void BeforeFilesChange(IEnumerable<string> fullPaths) => On(() =>
        {
            var open = OpenDocs();
            foreach (var p in fullPaths.Select(Norm).Where(open.ContainsKey))
            {
                var r = open[p].ForceReleaseLocks();
                _released.Add(p);
                Log.Info("Released " + Path.GetFileName(p) + " for update: " + r);
            }
        });

        // Load the new version of each open file. Read-only on disk opens read-only.
        public void AfterFilesChange(IEnumerable<string> fullPaths) => On(() =>
        {
            var open = OpenDocs();
            foreach (var p in fullPaths.Select(Norm).Concat(_released.ToList()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!open.TryGetValue(p, out var doc) || !File.Exists(p)) continue;
                var ro = new FileInfo(p).IsReadOnly;
                var r = doc.ReloadOrReplace(ro, p, true);
                Log.Info("Reloaded " + Path.GetFileName(p) + ": " + (swComponentReloadError_e)r);
            }
            _released.Clear();
        });

        public void AfterCheckOut(IEnumerable<string> fullPaths) => On(() =>
        {
            var open = OpenDocs();
            foreach (var p in fullPaths.Select(Norm).Where(open.ContainsKey))
            {
                var doc = open[p];
                if (doc.IsOpenedReadOnly())
                    Log.Info("SetReadOnlyState(false) for " + Path.GetFileName(p) + ": " + doc.SetReadOnlyState(false));
            }
        });

        private ModelDoc2 Get(string fullPath, bool openIfClosed)
        {
            var p = Norm(fullPath);
            if (OpenDocs().TryGetValue(p, out var d)) return d;
            if (!openIfClosed || !File.Exists(p)) return null;
            var type = TypeOf(p);
            if (type == swDocumentTypes_e.swDocNONE) return null;
            int errors = 0, warnings = 0;
            _app.DocumentVisible(false, (int)type);
            try
            {
                d = _app.OpenDoc6(p, (int)type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref errors, ref warnings);
            }
            finally { _app.DocumentVisible(true, (int)type); }
            if (d != null) { _openedByUs.Add(p); Log.Info("Opened " + Path.GetFileName(p) + " to read it"); }
            else Log.Warn("Could not open " + p + " (errors " + errors + ")");
            return d;
        }

        public static swDocumentTypes_e TypeOf(string path)
        {
            switch (VaultPaths.Kind(path))
            {
                case "part": return swDocumentTypes_e.swDocPART;
                case "assembly": return swDocumentTypes_e.swDocASSEMBLY;
                case "drawing": return swDocumentTypes_e.swDocDRAWING;
                default: return swDocumentTypes_e.swDocNONE;
            }
        }

        public CadInfo Describe(string fullPath) => On(() =>
        {
            var doc = Get(fullPath, true);
            if (doc == null) return null;
            var info = new CadInfo { SwVersion = Year };
            info.Properties = Props(doc.Extension.CustomPropertyManager[""]);
            var kind = VaultPaths.Kind(fullPath);
            if (kind != "drawing")
            {
                var active = (doc.GetActiveConfiguration() as Configuration)?.Name;
                foreach (var name in (doc.GetConfigurationNames() as object[] ?? new object[0]).Cast<string>())
                {
                    var c = new CadConfiguration { Name = name, Properties = Props(doc.Extension.CustomPropertyManager[name]) };
                    if (doc is PartDoc part)
                    {
                        var m = part.GetMaterialPropertyName2(name, out _);
                        if (!string.IsNullOrWhiteSpace(m)) c.Material = m;
                    }
                    if (name == active) c.Mass = Mass(doc);
                    info.Configurations.Add(c);
                }
                var act = info.Configurations.FirstOrDefault(c => c.Name == active);
                info.Mass = act?.Mass;
                info.Material = act?.Material;
            }
            if (doc is AssemblyDoc asm)
            {
                var comps = (asm.GetComponents(true) as object[] ?? new object[0]).OfType<Component2>()
                    .Where(c => !c.IsSuppressed() && !c.ExcludeFromBOM)
                    .Select(c => new { Path = c.GetPathName(), Config = c.ReferencedConfiguration })
                    .Where(c => !string.IsNullOrEmpty(c.Path) && !c.Path.Contains("^"));
                foreach (var g in comps.GroupBy(c => (Norm(c.Path), c.Config)))
                    info.References.Add(new CadReference { FullPath = g.Key.Item1, Configuration = g.Key.Config, Quantity = g.Count() });
            }
            else if (doc is DrawingDoc drw)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var v = drw.GetFirstView() as View; v != null; v = v.GetNextView() as View)
                {
                    var model = v.GetReferencedModelName();
                    if (string.IsNullOrEmpty(model) || !seen.Add(model + "|" + v.ReferencedConfiguration)) continue;
                    info.References.Add(new CadReference { FullPath = Norm(model), Configuration = v.ReferencedConfiguration });
                }
            }
            var deps = _app.GetDocumentDependencies2(Norm(fullPath), true, false, false);
            if (deps is object[] arr)
                for (var i = 1; i < arr.Length; i += 2)
                    if (arr[i] is string s && s.Length > 0) info.AllDependencies.Add(Norm(s));
            return info;
        });

        private static Dictionary<string, string> Props(CustomPropertyManager mgr)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (mgr == null) return d;
            foreach (var n in (mgr.GetNames() as object[] ?? new object[0]).Cast<string>())
            {
                mgr.Get6(n, false, out var raw, out var resolved, out _, out _);
                d[n] = string.IsNullOrEmpty(resolved) ? raw ?? "" : resolved;
            }
            return d;
        }

        private static double? Mass(ModelDoc2 doc)
        {
            try
            {
                if (doc.Extension.CreateMassProperty2() is MassProperty2 mp) { var m = mp.Mass; return m > 0 ? m : (double?)null; }
            }
            catch (Exception ex) { Log.Info("No mass for " + doc.GetTitle() + ": " + ex.Message); }
            return null;
        }

        public void WriteProperties(string fullPath, IDictionary<string, string> fileProps) => On(() =>
        {
            var doc = Get(fullPath, true) ?? throw new PdmException("Could not open " + Path.GetFileName(fullPath) + " to fill in its data card.");
            var mgr = doc.Extension.CustomPropertyManager[""];
            foreach (var kv in fileProps)
                mgr.Add3(kv.Key, (int)swCustomInfoType_e.swCustomInfoText, kv.Value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            // Writing a property does not mark the file changed (G1), so save it on purpose.
            Save(doc);
        });

        public void SaveAll(IEnumerable<string> fullPaths) => On(() =>
        {
            var open = OpenDocs();
            foreach (var p in fullPaths.Select(Norm).Where(open.ContainsKey))
                if (open[p].GetSaveFlag()) Save(open[p]);
        });

        private static void Save(ModelDoc2 doc)
        {
            int errors = 0, warnings = 0;
            if (!doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings))
                throw new PdmException("SOLIDWORKS could not save " + doc.GetTitle() + " (error " + errors + "). Save it yourself, then check in again.");
            Log.Info("Saved " + doc.GetTitle());
        }

        public Previews MakePreviews(string fullPath, string outDir) => On(() =>
        {
            var doc = Get(fullPath, true);
            if (doc == null) return null;
            // A file the add-in opened hidden has no view to take a picture of. Show it for a moment, isometric and zoomed to fit.
            // A file the student has open keeps their own view.
            var hidden = !doc.Visible;
            if (hidden)
            {
                doc.Visible = true;
                if (VaultPaths.Kind(fullPath) != "drawing") doc.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
                doc.ViewZoomtofit2();
            }
            var result = new Previews();
            try
            {
                var exts = VaultPaths.Kind(fullPath) == "drawing" ? new[] { ".png" } : new[] { ".png", ".glb" };
                foreach (var ext in exts)
                {
                    var target = Path.Combine(outDir, Guid.NewGuid().ToString("N") + ext);
                    int errors = 0, warnings = 0;
                    var ok = doc.Extension.SaveAs3(target, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, null, ref errors, ref warnings);
                    if (!ok || !File.Exists(target)) { Log.Warn("Preview " + ext + " for " + doc.GetTitle() + " failed (" + errors + ")"); continue; }
                    if (ext == ".png") result.Png = target; else result.Glb = target;
                }
            }
            finally
            {
                if (hidden) doc.Visible = false;
            }
            Log.Info("Previews for " + doc.GetTitle() + ": " + (result.Png != null ? "png " : "") + (result.Glb != null ? "glb" : ""));
            return result.Png == null && result.Glb == null ? null : result;
        });

        public void Finish() => On(() =>
        {
            foreach (var p in _openedByUs.ToList())
            {
                var d = OpenDocs().TryGetValue(p, out var doc) ? doc : null;
                if (d != null && d.Visible) continue;
                if (d != null) _app.CloseDoc(d.GetTitle());
            }
            _openedByUs.Clear();
        });

        // Children of an assembly or drawing, all levels, as full paths. Works on closed files.
        public List<string> Dependencies(string fullPath) => On(() =>
        {
            var list = new List<string>();
            if (_app.GetDocumentDependencies2(Norm(fullPath), true, false, false) is object[] arr)
                for (var i = 1; i < arr.Length; i += 2)
                    if (arr[i] is string s && s.Length > 0) list.Add(Norm(s));
            return list;
        });

        public void Open(string fullPath) => On(() =>
        {
            int errors = 0, warnings = 0;
            var type = TypeOf(fullPath);
            if (type == swDocumentTypes_e.swDocNONE) { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true }); return; }
            var d = _app.OpenDoc6(fullPath, (int)type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref errors, ref warnings);
            if (d == null) throw new PdmException("SOLIDWORKS could not open " + Path.GetFileName(fullPath) + " (error " + errors + ").");
            _app.ActivateDoc3(d.GetTitle(), true, (int)swRebuildOnActivation_e.swUserDecision, ref errors);
        });
    }
}

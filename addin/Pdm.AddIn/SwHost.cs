using System;
using System.Globalization;
using System.Xml.Linq;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Frc6147.Pdm.AddIn
{
    // ICadHost with SOLIDWORKS. Pdm.Core calls in from background threads; every SOLIDWORKS call runs on its own thread.
    internal sealed class SwHost : ICadHost, IDataCardHost, ICadDependencyReader
    {
        private readonly SldWorks _app;
        private readonly Dispatcher _ui;
        private readonly List<string> _openedByUs = new List<string>();
        private readonly HashSet<string> _released = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string TeamMaterialDatabase { get; set; }
        public string VaultRoot { get; set; }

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

        private T WithVaultSearch<T>(string fullPath, Func<T> operation)
        {
            var path = VaultRoot == null ? null : VaultPaths.ToVault(VaultRoot, fullPath);
            if (path == null || VaultPaths.Kind(path) == "part") return operation();
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetDirectoryName(fullPath), VaultRoot };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<string>();
            pending.Enqueue(path);
            while (pending.Count > 0)
            {
                var next = pending.Dequeue();
                if (!seen.Add(next) || !(MetaFile.Read(VaultRoot, next)?["references"] is JsonArray references)) continue;
                foreach (var row in references.OfType<JsonObject>())
                {
                    var reference = (string)row["path"];
                    if (!VaultPaths.IsCad(reference)) continue;
                    var child = VaultPaths.ToFull(VaultRoot, reference);
                    if (!string.Equals(VaultPaths.ToVault(VaultRoot, child), reference, StringComparison.OrdinalIgnoreCase)) continue;
                    folders.Add(Path.GetDirectoryName(child));
                    pending.Enqueue(reference);
                }
            }
            var folderType = (int)swSearchFolderTypes_e.swDocumentType;
            var toggle = (int)swUserPreferenceToggle_e.swUseFolderSearchRules;
            var previous = _app.GetSearchFolders(folderType);
            var search = _app.GetUserPreferenceToggle(toggle);
            try
            {
                _app.SetSearchFolders(folderType, string.Join(";", folders.Where(Directory.Exists)));
                _app.SetUserPreferenceToggle(toggle, true);
                return operation();
            }
            finally
            {
                _app.SetSearchFolders(folderType, previous);
                _app.SetUserPreferenceToggle(toggle, search);
            }
        }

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
                Log.Info("Reloaded " + Path.GetFileName(p) + ": " + (swComponentReloadError_e)r + (doc.GetSaveFlag() ? ", marked changed" : ""));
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

        public void AfterCheckOutEnds(IEnumerable<string> fullPaths) => On(() =>
        {
            var open = OpenDocs();
            foreach (var p in fullPaths.Select(Norm).Where(open.ContainsKey))
            {
                var doc = open[p];
                if (doc.IsOpenedReadOnly() || doc.GetSaveFlag() || !File.Exists(p) || !new FileInfo(p).IsReadOnly) continue;
                Log.Info("SetReadOnlyState(true) for " + Path.GetFileName(p) + ": " + doc.SetReadOnlyState(true) +
                    (doc.GetSaveFlag() ? ", marked changed" : "") + (doc.Visible ? "" : ", hidden"));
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
                d = WithVaultSearch(p, () => _app.OpenDoc6(p, (int)type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref errors, ref warnings));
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

        internal string Executable => On(() =>
        {
            using (var process = System.Diagnostics.Process.GetProcessById(_app.GetProcessID()))
                return process.MainModule.FileName;
        });

        public void ExportShop(string fullPath, string directory, string prefix, CadInfo info,
            Func<string, Func<bool>, bool> selectFace = null) => On(() =>
        {
            var doc = Get(fullPath, true) ?? throw new PdmException("Could not open the file for export.");
            var active = _app.ActiveDoc as ModelDoc2;
            var hidden = !doc.Visible;
            if (hidden) doc.Visible = true;
            int activationError = 0;
            doc = _app.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activationError) as ModelDoc2;
            if (doc == null || !string.Equals(doc.GetPathName(), fullPath, StringComparison.OrdinalIgnoreCase))
                throw new PdmException("Could not activate the file for export.");
            var original = (doc.GetActiveConfiguration() as Configuration)?.Name;
            void Export(string file)
            {
                int errors = 0, warnings = 0;
                doc.ClearSelection2(true);
                if (!doc.Extension.SaveAs3(file, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy), null, null, ref errors, ref warnings) ||
                    !File.Exists(file) || new FileInfo(file).Length == 0) throw new PdmException("Could not export " + Path.GetFileName(file) + ".");
            }
            string Output(string name)
            {
                var path = Path.Combine(directory, name);
                if (File.Exists(path)) throw new PdmException("Two shop files have the same name: " + name);
                return path;
            }
            try
            {
                if (doc is DrawingDoc) { Export(Output(prefix + ".pdf")); return; }
                foreach (var config in info.Configurations.OrderByDescending(c => c.Name == original))
                {
                    if (config.Name != (doc.GetActiveConfiguration() as Configuration)?.Name && !doc.ShowConfiguration2(config.Name))
                        throw new PdmException("Could not open configuration " + config.Name + ".");
                    var name = prefix + " " + System.Text.RegularExpressions.Regex.Replace(config.Name, "[^a-zA-Z0-9._ -]", "_");
                    config.Properties.TryGetValue("Process", out var process);
                    if (string.IsNullOrWhiteSpace(process)) info.Properties.TryGetValue("Process", out process);
                    if (process == "CNC router" || process == "Laser")
                    {
                        if (!(doc is PartDoc part)) throw new PdmException("Choose the part to export as DXF.");
                        var file = Output(name + ".dxf");
                        var sheetMetal = (part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[])?.OfType<Body2>().Any(b => b.IsSheetMetal()) == true;
                        var selection = (SelectionMgr)doc.SelectionManager;
                        bool HasFace() => (_app.ActiveDoc as ModelDoc2)?.GetPathName() == fullPath &&
                            selection.GetSelectedObjectCount2(-1) == 1 && selection.GetSelectedObject6(1, -1) is Face2 face &&
                            ((Surface)face.GetSurface()).IsPlane();
                        if (!sheetMetal && !HasFace() && !(selectFace ?? Ui.Ask.SelectFace)(config.Name, HasFace))
                            throw new PdmException("Release canceled at the DXF face selection.");
                        var mode = sheetMetal ? swExportToDWG_e.swExportToDWG_ExportSheetMetal : swExportToDWG_e.swExportToDWG_ExportSelectedFacesOrLoops;
                        if (!part.ExportToDWG2(file, fullPath, (int)mode, true, null, false, false, sheetMetal ? 1 : 0, null) ||
                            !File.Exists(file) || new FileInfo(file).Length == 0) throw new PdmException("Could not export the DXF for " + config.Name + ".");
                    }
                    Export(Output(name + ".step"));
                    if (process == "3D print") Export(Output(name + ".stl"));
                }
            }
            finally
            {
                if (original != null) doc.ShowConfiguration2(original);
                if (active != null && active.GetPathName() != doc.GetPathName())
                    _app.ActivateDoc3(active.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activationError);
                if (hidden) doc.Visible = false;
            }
        });

        public SldWorks OpenHistorical(string snapshot, string vaultPath, string vaultRoot)
        {
            var viewer = SwSession.Start(Executable);
            try
            {
                OpenSnapshot(viewer, snapshot, vaultPath, vaultRoot);
                viewer.Visible = true;
                viewer.UserControl = true;
                return viewer;
            }
            catch { viewer.ExitApp(); throw; }
        }

        internal static void OpenSnapshot(SldWorks viewer, string snapshot, string vaultPath, string vaultRoot)
        {
            var root = snapshot.Substring(0, snapshot.Length - vaultPath.Length).TrimEnd('\\');
            var copies = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(VaultPaths.IsCad).ToList();
            var paths = copies.Select(f => VaultPaths.ToVault(root, f)).ToList();
            foreach (var file in copies)
            {
                if (!(viewer.GetDocumentDependencies2(file, false, false, false) is object[] deps)) continue;
                for (var i = 1; i < deps.Length; i += 2)
                {
                    var oldPath = (string)deps[i];
                    if (!VaultPaths.IsCad(oldPath)) continue;
                    if (VaultPaths.IsInside(root, oldPath)) continue;
                    var relative = Vault.HistoricalReference(oldPath, vaultRoot, paths);
                    if (relative == null || !File.Exists(VaultPaths.ToFull(root, relative)))
                        throw new PdmException("History could not find the saved reference for " + Path.GetFileName(oldPath) + ".");
                    var copy = new FileInfo(file);
                    copy.IsReadOnly = false;
                    try
                    {
                        if (!viewer.ReplaceReferencedDocument(file, oldPath, VaultPaths.ToFull(root, relative)))
                            throw new PdmException("Could not open the historical reference for " + Path.GetFileName(oldPath) + ".");
                    }
                    finally { copy.IsReadOnly = true; }
                }
            }
            var folderType = (int)swSearchFolderTypes_e.swDocumentType;
            var toggle = (int)swUserPreferenceToggle_e.swUseFolderSearchRules;
            var previous = viewer.GetSearchFolders(folderType);
            var search = viewer.GetUserPreferenceToggle(toggle);
            try
            {
                viewer.SetSearchFolders(folderType, string.Join(";", copies.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase)));
                viewer.SetUserPreferenceToggle(toggle, true);
                int errors = 0, warnings = 0;
                var doc = viewer.OpenDoc6(snapshot, (int)TypeOf(snapshot), (int)(swOpenDocOptions_e.swOpenDocOptions_ReadOnly |
                    swOpenDocOptions_e.swOpenDocOptions_Silent), "", ref errors, ref warnings);
                if (doc == null || errors != 0) throw new PdmException("The historical file could not be opened.");
                var embedded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var assembly in (viewer.GetDocuments() as object[] ?? Array.Empty<object>()).OfType<AssemblyDoc>())
                    foreach (var component in (assembly.GetComponents(false) as object[] ?? Array.Empty<object>()).OfType<Component2>())
                        if (component.IsVirtual && !string.IsNullOrWhiteSpace(component.GetPathName()))
                            embedded.Add(Norm(component.GetPathName()));
                if (viewer.GetDocumentDependencies2(snapshot, true, true, false) is object[] resolved)
                    for (int i = 1; i < resolved.Length; i += 2)
                    {
                        var path = resolved[i] as string;
                        if (!string.IsNullOrWhiteSpace(path) && (embedded.Contains(Norm(path)) ||
                            File.Exists(path) && VaultPaths.IsInside(root, path))) continue;
                        throw new PdmException("The historical file could not resolve " + (path ?? "a reference") +
                            " inside its temporary folder.");
                    }
            }
            finally
            {
                viewer.SetSearchFolders(folderType, previous);
                viewer.SetUserPreferenceToggle(toggle, search);
            }
        }

        public List<string> OpenParents(string child) => OpenDocs().Where(p =>
            Dependencies(p.Key).Any(d => string.Equals(d, child, StringComparison.OrdinalIgnoreCase))).Select(p => p.Key).ToList();

        public void CloseClean(string path)
        {
            if (!OpenDocs().TryGetValue(path, out var doc)) return;
            if (doc.GetSaveFlag()) throw new PdmException("Save changes to " + doc.GetTitle() + " first.");
            _app.CloseDoc(doc.GetTitle());
            if (OpenDocs().ContainsKey(path)) throw new PdmException("Close assemblies using " + Path.GetFileName(path) + " first.");
        }

        public void CopyCad(string source, string target)
        {
            if (File.Exists(target)) throw new PdmException("The destination already exists.");
            var doc = Get(source, true) ?? throw new PdmException("Could not open " + Path.GetFileName(source) + ".");
            int errors = 0, warnings = 0;
            if (!doc.Extension.SaveAs3(target, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)(swSaveAsOptions_e.swSaveAsOptions_Copy | swSaveAsOptions_e.swSaveAsOptions_Silent), null, null, ref errors, ref warnings))
                throw new PdmException("Could not save " + Path.GetFileName(target) + ".");
        }

        public void RepointClosed(string parent, string oldChild, string newChild)
        {
            if (OpenDocs().ContainsKey(parent)) throw new PdmException("Close " + Path.GetFileName(parent) + " to update its references.");
            if (!_app.ReplaceReferencedDocument(parent, oldChild, newChild))
                throw new PdmException("Could not update the reference in " + Path.GetFileName(parent) + ".");
        }

        public IList<string> StoredReferences(string fullPath) => On(() =>
        {
            var deps = _app.GetDocumentDependencies2(fullPath, false, false, false) as object[] ?? new object[0];
            return (IList<string>)deps.Where((s, i) => i % 2 == 1).OfType<string>().ToList();
        });

        public List<string> DirectDependencies(string path)
        {
            var deps = WithVaultSearch(path, () => _app.GetDocumentDependencies2(path, false, true, false)) as object[] ?? new object[0];
            return deps.Where((s, i) => i % 2 == 1).OfType<string>().Where(Path.IsPathRooted).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public AssemblyDoc InsertTarget()
        {
            if (!(_app.ActiveDoc is AssemblyDoc assembly)) throw new PdmException("Open an assembly first.");
            var active = (ModelDoc2)assembly;
            if (active.IsOpenedReadOnly()) throw new PdmException("Check out the assembly first.");
            return assembly;
        }

        public void InsertComponent(string fullPath)
        {
            var assembly = InsertTarget();
            if (Get(fullPath, true) == null) throw new PdmException("Could not load the component.");
            if (assembly.AddComponent5(fullPath, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
                "", false, "", 0, 0, 0) == null) throw new PdmException("Could not insert the component.");
        }

        public string ActivePath => (_app.ActiveDoc as ModelDoc2)?.GetPathName();

        // Converts a STEP file into a standalone library part with these card values.
        public void MakeLibraryPart(string step, string output, string template, IDictionary<string, string> card) => On(() =>
        {
            using (var cad = new LibraryCad(_app, false))
                cad.Make(step, output, template, "", new double[0], card.Keys.ToArray(), card.Values.ToArray());
        });

        public void NewDocument(string template, string destination, string model, IDictionary<string, string> properties = null)
        {
            if (File.Exists(destination)) throw new PdmException("A file with this name already exists.");
            var doc = _app.NewDocument(template, 0, 0, 0) as ModelDoc2;
            if (doc == null) throw new PdmException("SOLIDWORKS could not open this template.");
            if (model != null)
            {
                if (!(doc is DrawingDoc drawing) || !drawing.Create3rdAngleViews2(model))
                    throw new PdmException("SOLIDWORKS could not add the model views to the drawing.");
                if (drawing.GetFirstView() is View sheetView && sheetView.GetNextView() is View modelView)
                    ((Sheet)drawing.GetCurrentSheet()).CustomPropertyView = modelView.Name;
                FitDrawing(doc, drawing);
            }
            if (properties != null) PutProperties(doc, properties);
            int errors = 0, warnings = 0;
            if (!doc.Extension.SaveAs3(destination, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref errors, ref warnings))
                throw new PdmException("SOLIDWORKS could not save the new file (error " + errors + ").");
        }

        internal static void FitDrawing(ModelDoc2 doc, DrawingDoc drawing)
        {
            var sheet = (Sheet)drawing.GetCurrentSheet();
            double width = 0, height = 0;
            sheet.GetSize(ref width, ref height);
            var views = new List<View>();
            for (var view = ((View)drawing.GetFirstView()).GetNextView() as View; view != null; view = view.GetNextView() as View)
                views.Add(view);
            doc.ForceRebuild3(false);
            if (views.Count > 0)
            {
                const double inset = 0.020;
                var bottom = sheet.TitleBlock == null ? inset : 0.069;
                var availableWidth = width - 2 * inset;
                var availableHeight = height - inset - bottom;
                var baseView = views[0];
                var outlines = views.Select(v => (double[])v.GetOutline()).ToArray();
                var boxWidth = outlines.Max(b => b[2]) - outlines.Min(b => b[0]);
                var boxHeight = outlines.Max(b => b[3]) - outlines.Min(b => b[1]);
                var factor = Math.Min(availableWidth / boxWidth, availableHeight / boxHeight);
                if (MaterialCatalog.Positive(factor) && factor < 1)
                {
                    var denominator = Math.Ceiling(1 / (baseView.ScaleDecimal * factor * 0.8));
                    sheet.SetScale(1, denominator, false, false);
                    doc.ForceRebuild3(false);
                    outlines = views.Select(v => (double[])v.GetOutline()).ToArray();
                }
                var position = (double[])baseView.Position;
                position[0] += width / 2 - (outlines.Max(b => b[2]) + outlines.Min(b => b[0])) / 2;
                position[1] += (height - inset + bottom) / 2 - (outlines.Max(b => b[3]) + outlines.Min(b => b[1])) / 2;
                baseView.Position = position;
            }

            if (sheet.TitleBlock?.GetNotes() is object[] notes)
            {
                foreach (var note in notes.OfType<Note>())
                {
                    var extent = note.GetExtent() as double[];
                    if (extent == null || extent.Length < 6 || extent[3] <= width - 0.015) continue;
                    var annotation = (Annotation)note.GetAnnotation();
                    if (!(annotation.GetTextFormat(0) is TextFormat format)) continue;
                    var available = width - 0.018 - extent[0];
                    if (available <= 0) continue;
                    format.WidthFactor *= available / (extent[3] - extent[0]);
                    annotation.SetTextFormat(0, false, format);
                }
            }
            doc.ForceRebuild3(false);
            doc.ViewZoomtofit2();
        }

        public CadInfo Describe(string fullPath) => Describe(fullPath, true);

        internal CadInfo ReadCardProperties(string fullPath) => Describe(fullPath, false);

        private CadInfo Describe(string fullPath, bool inspectGeometry) => On(() =>
        {
            var doc = Get(fullPath, true);
            if (doc == null) return null;
            var info = new CadInfo { SwVersion = Year };
            info.Properties = Props(doc.Extension.CustomPropertyManager[""]);
            var kind = VaultPaths.Kind(fullPath);
            if (kind != "drawing")
            {
                var active = (doc.GetActiveConfiguration() as Configuration)?.Name;
                try
                {
                    foreach (var name in (doc.GetConfigurationNames() as object[] ?? new object[0]).Cast<string>())
                    {
                        var c = new CadConfiguration { Name = name, Properties = Props(doc.Extension.CustomPropertyManager[name]) };
                        info.Configurations.Add(c);
                        if (doc is PartDoc part)
                        {
                            var m = part.GetMaterialPropertyName2(doc.GetConfigurationCount() == 1 ? "" : name, out _);
                            if (!string.IsNullOrWhiteSpace(m))
                            {
                                c.Material = m;
                                if (!c.Properties.ContainsKey("Material")) c.Properties["Material"] = m;
                            }
                        }
                        if (!inspectGeometry) continue;
                        if (name == active || doc.ShowConfiguration2(name)) ReadMass(doc, c);
                        if (c.Mass.HasValue) c.Properties["Mass source"] = c.MeasuredMass ? "Measured" : "SOLIDWORKS";
                        if (c.VolumeCm3.HasValue) c.Properties["Model volume (cm3)"] = c.VolumeCm3.Value.ToString("G10", CultureInfo.InvariantCulture);
                    }
                }
                finally
                {
                    if (inspectGeometry && active != null && (doc.GetActiveConfiguration() as Configuration)?.Name != active)
                        doc.ShowConfiguration2(active);
                }
                var act = info.Configurations.FirstOrDefault(c => c.Name == active);
                info.Mass = act?.Mass;
                info.Material = act?.Material;
            }
            if (!inspectGeometry) return info;
            var embedded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (doc is AssemblyDoc asm)
            {
                foreach (var component in (asm.GetComponents(false) as object[] ?? new object[0]).OfType<Component2>().Where(c => c.IsVirtual))
                    if (!string.IsNullOrEmpty(component.GetPathName())) embedded.Add(Norm(component.GetPathName()));
                var comps = (asm.GetComponents(true) as object[] ?? new object[0]).OfType<Component2>()
                    .Where(c => !c.IsSuppressed() && !c.ExcludeFromBOM && !c.IsVirtual)
                    .Select(c => new { Path = c.GetPathName(), Config = c.ReferencedConfiguration })
                    .Where(c => !string.IsNullOrEmpty(c.Path));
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
            var deps = WithVaultSearch(fullPath, () => _app.GetDocumentDependencies2(Norm(fullPath), true, true, false));
            if (deps is object[] arr)
                for (var i = 1; i < arr.Length; i += 2)
                    if (arr[i] is string s && s.Length > 0 && !embedded.Contains(Norm(s))) info.AllDependencies.Add(Norm(s));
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

        private static void ReadMass(ModelDoc2 doc, CadConfiguration config)
        {
            try
            {
                if (!(doc.Extension.CreateMassProperty2() is MassProperty2 mass)) return;
                mass.UseSystemUnits = true;
                mass.Recalculate();
                config.MeasuredMass = (mass.GetOverrideOptions() as MassPropertyOverrideOptions)?.OverrideMass == true;
                var kg = mass.Mass;
                var volume = mass.Volume * 1e6;
                if (MaterialCatalog.Positive(volume)) config.VolumeCm3 = volume;
                if (MaterialCatalog.Positive(kg) && (config.MeasuredMass || config.VolumeCm3.HasValue)) config.Mass = kg;
            }
            catch (Exception ex) { Log.Info("No mass for " + doc.GetTitle() + ": " + ex.Message); }
        }

        private static void SetMeasuredMass(ModelDoc2 doc, string configuration, string input)
        {
            var active = (doc.GetActiveConfiguration() as Configuration)?.Name;
            try
            {
                if (configuration != active && !doc.ShowConfiguration2(configuration))
                    throw new PdmException("Could not open configuration " + configuration + ".");
                var mass = (MassProperty2)doc.Extension.CreateMassProperty2();
                mass.UseSystemUnits = true;
                var options = (MassPropertyOverrideOptions)mass.GetOverrideOptions();
                options.OverrideMass = input != null;
                if (input != null) options.SetOverrideMassValue(double.Parse(input, CultureInfo.InvariantCulture));
                if (!mass.SetOverrideOptions(options, (int)swInConfigurationOpts_e.swThisConfiguration, null))
                    throw new PdmException("SOLIDWORKS could not set the measured mass.");
                mass.Recalculate();
                doc.ForceRebuild3(false);
            }
            finally { if (active != null && active != configuration) doc.ShowConfiguration2(active); }
        }

        public void SyncMaterialCatalog()
        {
            var profiles = MaterialCatalog.Load(VaultRoot);
            if (profiles.Count > 0 && File.Exists(TeamMaterialDatabase) && !VaultPaths.IsLfsPointer(TeamMaterialDatabase))
                PrepareMaterialDatabase(profiles);
        }

        private string PrepareMaterialDatabase(IList<MaterialProfile> profiles)
        {
            if (TeamMaterialDatabase == null || !File.Exists(TeamMaterialDatabase) || VaultPaths.IsLfsPointer(TeamMaterialDatabase))
                throw new PdmException("The team materials are missing. Choose Get latest.");
            if (profiles.Count == 0) return TeamMaterialDatabase;
            var folder = Path.Combine(VaultRoot, ".git", "pdm-materials");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "6147 Material Profiles.sldmat");
            var baseline = XDocument.Load(TeamMaterialDatabase);
            var existing = baseline.Descendants("material").ToDictionary(m => (string)m.Attribute("name"), StringComparer.OrdinalIgnoreCase);
            baseline.Root.RemoveNodes();
            var category = new XElement("classification", new XAttribute("name", "6147 Material Profiles"));
            baseline.Root.Add(category);
            for (var i = 0; i < profiles.Count; i++)
            {
                var profile = profiles[i];
                var material = existing.TryGetValue(profile.Name, out var original) && profile.Kind == "stock"
                    ? new XElement(original)
                    : new XElement("material", new XAttribute("name", profile.Name), new XAttribute("envdata", "0"),
                        new XElement("physicalproperties", new XElement("DENS", new XAttribute("displayname", "Mass density"))));
                material.SetAttributeValue("matid", 10000 + i);
                material.Element("physicalproperties").Element("DENS").SetAttributeValue("value",
                    profile.DensityKgM3.ToString("R", CultureInfo.InvariantCulture));
                category.Add(material);
            }
            var text = baseline.ToString();
            if (!File.Exists(path) || File.ReadAllText(path) != text)
            {
                File.WriteAllText(path + ".tmp", text);
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
                else File.Move(path + ".tmp", path);
            }
            var preference = (int)swUserPreferenceStringValue_e.swFileLocationsMaterialDatabases;
            var locations = _app.GetUserPreferenceStringValue(preference) ?? "";
            // SOLIDWORKS finds the database by file name in the first folder that has it, so this vault goes first
            // and other vaults' profile folders are dropped.
            var others = locations.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(l => !l.TrimEnd('\\').EndsWith(Path.Combine(".git", "pdm-materials"), StringComparison.OrdinalIgnoreCase));
            var wanted = string.Join(";", new[] { folder }.Concat(others));
            if (!string.Equals(wanted, locations, StringComparison.OrdinalIgnoreCase))
                _app.SetUserPreferenceStringValue(preference, wanted);
            return path;
        }

        public void WriteProperties(string fullPath, IDictionary<string, string> fileProps) => On(() =>
        {
            var doc = Get(fullPath, true) ?? throw new PdmException("Could not open " + Path.GetFileName(fullPath) + " to fill in its data card.");
            PutProperties(doc, fileProps);
            Save(doc);
        });

        public void SetMaterials(string fullPath, IDictionary<string, string> materials) => On(() =>
        {
            var doc = Get(fullPath, true) ?? throw new PdmException("Could not open " + Path.GetFileName(fullPath) + " to set its material.");
            if (!(doc is PartDoc part) || TeamMaterialDatabase == null) return;
            var database = PrepareMaterialDatabase(MaterialCatalog.Load(VaultRoot));
            foreach (var kv in materials)
            {
                var configuration = doc.GetConfigurationCount() == 1 ? "" : kv.Key;
                part.SetMaterialPropertyName2(configuration, Path.GetFileName(database), kv.Value);
                if ((part.GetMaterialPropertyName2(configuration, out _) ?? "") != kv.Value)
                    throw new PdmException("SOLIDWORKS could not assign " + kv.Value + " to " + kv.Key + ".");
                doc.Extension.CustomPropertyManager[kv.Key].Add3("Material", (int)swCustomInfoType_e.swCustomInfoText, kv.Value,
                    (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            }
            Save(doc);
        });

        public void SetMeasuredMasses(string fullPath, IDictionary<string, double?> masses) => On(() =>
        {
            var doc = Get(fullPath, true) ?? throw new PdmException("Could not open " + Path.GetFileName(fullPath) + " to set its weight.");
            foreach (var kv in masses)
                SetMeasuredMass(doc, kv.Key, kv.Value?.ToString("R", CultureInfo.InvariantCulture));
            Save(doc);
        });

        private static void PutProperties(ModelDoc2 doc, IDictionary<string, string> fileProps)
        {
            var mgr = doc.Extension.CustomPropertyManager[""];
            foreach (var kv in fileProps)
            {
                if (kv.Value == null)
                {
                    mgr.Delete2(kv.Key);
                    continue;
                }
                if (mgr.Add3(kv.Key, (int)swCustomInfoType_e.swCustomInfoText, kv.Value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue) != 0)
                    throw new PdmException("SOLIDWORKS could not set " + kv.Key + ".");
            }
        }

        public bool EditCard(string fullPath, string vaultPath, VaultRules rules, CadInfo info, string designer) => On(() =>
        {
            var doc = Get(fullPath, true) ?? throw new PdmException("Could not open this file.");
            if (doc.IsOpenedReadOnly()) throw new PdmException("Check out this file to edit its data card.");
            var materials = MaterialCatalog.Load(VaultRoot);
            var changes = Ui.CardForm.Edit(vaultPath, rules, info, designer, materials: materials);
            if (changes == null) return false;
            foreach (var edit in changes)
            {
                if (edit.IsMass) { SetMeasuredMass(doc, edit.Configuration, edit.Value); continue; }
                if (edit.Name == "Material" && doc is PartDoc part && TeamMaterialDatabase != null)
                {
                    var database = PrepareMaterialDatabase(materials);
                    var configuration = doc.GetConfigurationCount() == 1 ? "" : edit.Configuration;
                    part.SetMaterialPropertyName2(configuration, Path.GetFileName(database), edit.Value);
                    if ((part.GetMaterialPropertyName2(configuration, out _) ?? "") != edit.Value)
                        throw new PdmException("SOLIDWORKS could not assign " + edit.Value + " to " + edit.Configuration + ".");
                }
                var manager = doc.Extension.CustomPropertyManager[edit.Configuration];
                var result = manager.Add3(edit.Name, (int)(edit.IsNumber ? swCustomInfoType_e.swCustomInfoNumber : swCustomInfoType_e.swCustomInfoText), edit.Value,
                    (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                if (result != 0) throw new PdmException("Could not set " + edit.Name + ". Check its property type in SOLIDWORKS.");
            }
            if (changes.Count > 0) Save(doc);
            return true;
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

        public Previews MakePreviews(string fullPath, string outDir) => MakePreviews(fullPath, outDir, true);

        internal Previews MakePreviews(string fullPath, string outDir, bool saveViewChanges) => On(() =>
        {
            var doc = Get(fullPath, true);
            if (doc == null) return null;
            // A file the add-in opened hidden has no view to take a picture of. Show it for a moment, isometric and zoomed to fit.
            // A file the student has open keeps their own view.
            var previous = (_app.ActiveDoc as ModelDoc2)?.GetPathName();
            var hidden = !doc.Visible;
            var wasChanged = doc.GetSaveFlag();
            int activation = 0;
            if (hidden) doc.Visible = true;
            var active = _app.ActivateDoc3(doc.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activation) as ModelDoc2;
            if (active == null || !string.Equals(active.GetPathName(), fullPath, StringComparison.OrdinalIgnoreCase))
            {
                if (hidden) doc.Visible = false;
                return null;
            }
            if (hidden)
            {
                if (VaultPaths.Kind(fullPath) != "drawing") doc.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
                doc.ViewZoomtofit2();
            }
            doc.GraphicsRedraw2();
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
                if (!string.IsNullOrEmpty(previous) && !string.Equals(previous, fullPath, StringComparison.OrdinalIgnoreCase) &&
                    OpenDocs().TryGetValue(previous, out var prior))
                    _app.ActivateDoc3(prior.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activation);
                if (hidden) doc.Visible = false;
            }
            // Showing a drawing can update its views. Save that now so it goes into this check in.
            if (saveViewChanges && !wasChanged && doc.GetSaveFlag()) Save(doc);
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
            var d = WithVaultSearch(fullPath, () => _app.OpenDoc6(fullPath, (int)type, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref errors, ref warnings));
            if (d == null) throw new PdmException("SOLIDWORKS could not open " + Path.GetFileName(fullPath) + " (error " + errors + ").");
            _app.ActivateDoc3(d.GetTitle(), true, (int)swRebuildOnActivation_e.swUserDecision, ref errors);
        });
    }
}

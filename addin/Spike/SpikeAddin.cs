using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;

[assembly: ComVisible(false)]

namespace Frc6147.PdmSpike
{
    // Register-Spike.ps1 reads the Guid and ProgId from this file.
    [ComVisible(true)]
    [Guid("4EA4D9BA-9AFC-4B50-9488-557FB3F9B2AD")]
    [ProgId("Frc6147.PdmSpike")]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class SpikeAddin : ISwAddin
    {
        public const string PropName = "6147Spike";

        private SldWorks _app;
        private TaskpaneView _pane;
        private PaneHost _host;
        private readonly Dictionary<object, DocWatch> _docs = new Dictionary<object, DocWatch>();

        internal SldWorks App => _app;
        internal bool BlockSave { get; set; }

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            try
            {
                _app = (SldWorks)ThisSW;
                Log.Write("ConnectToSW: SOLIDWORKS " + _app.RevisionNumber() + ", cookie " + Cookie +
                          ", CLR " + System.Environment.Version + ", 64-bit " + System.Environment.Is64BitProcess);
                CreatePane();
                _app.FileOpenPostNotify += OnFileOpenPost;
                _app.ActiveModelDocChangeNotify += OnActiveDocChange;
                _app.FileNewNotify2 += OnFileNew;
                _app.DocumentLoadNotify2 += OnDocumentLoad;
                WatchOpenDocs();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("ConnectToSW", ex);
                return false;
            }
        }

        public bool DisconnectFromSW()
        {
            try
            {
                Log.Write("DisconnectFromSW");
                _app.FileOpenPostNotify -= OnFileOpenPost;
                _app.ActiveModelDocChangeNotify -= OnActiveDocChange;
                _app.FileNewNotify2 -= OnFileNew;
                _app.DocumentLoadNotify2 -= OnDocumentLoad;
                foreach (var w in _docs.Values.ToList()) w.Detach();
                _docs.Clear();
                _pane?.DeleteView();
                _host?.Dispose();
                if (_pane != null) Marshal.ReleaseComObject(_pane);
                _pane = null;
                _app = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            catch (Exception ex)
            {
                Log.Error("DisconnectFromSW", ex);
            }
            return true;
        }

        private void CreatePane()
        {
            var icons = MakeIcons();
            _pane = _app.CreateTaskpaneView3(icons, "6147 Spike");
            _host = new PaneHost(this);
            _host.CreateControl();
            var ok = _pane.DisplayWindowFromHandlex64(_host.Handle.ToInt64());
            Log.Write("Task pane created, DisplayWindowFromHandlex64 returned " + ok);
        }

        // Plain square icons in the six sizes CreateTaskpaneView3 asks for.
        private static string[] MakeIcons()
        {
            var dir = Path.Combine(Log.Folder, "icons");
            Directory.CreateDirectory(dir);
            var paths = new List<string>();
            foreach (var size in new[] { 20, 32, 40, 64, 96, 128 })
            {
                var path = Path.Combine(dir, "pane" + size + ".png");
                if (!File.Exists(path))
                {
                    using (var bmp = new Bitmap(size, size))
                    using (var g = Graphics.FromImage(bmp))
                    using (var font = new Font("Segoe UI", size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        g.Clear(Color.FromArgb(192, 192, 192));
                        var pad = Math.Max(1, size / 10);
                        g.FillRectangle(new SolidBrush(Color.FromArgb(31, 95, 191)), pad, pad, size - 2 * pad, size - 2 * pad);
                        var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.DrawString("P", font, Brushes.White, new RectangleF(0, 0, size, size), fmt);
                        bmp.Save(path, ImageFormat.Png);
                    }
                }
                paths.Add(path);
            }
            return paths.ToArray();
        }

        private void WatchOpenDocs()
        {
            var docs = _app.GetDocuments() as object[];
            if (docs == null) return;
            foreach (var d in docs) Watch(d as ModelDoc2);
        }

        private void Watch(ModelDoc2 doc)
        {
            if (doc == null || _docs.ContainsKey(doc)) return;
            var w = new DocWatch(this, doc);
            _docs[doc] = w;
        }

        internal void Forget(DocWatch w)
        {
            _docs.Remove(w.Doc);
        }

        private int OnFileOpenPost(string fileName)
        {
            Log.Write("EVENT FileOpenPostNotify: " + fileName);
            WatchOpenDocs();
            return 0;
        }

        private int OnActiveDocChange()
        {
            var doc = _app.ActiveDoc as ModelDoc2;
            Log.Write("EVENT ActiveModelDocChangeNotify: " + (doc == null ? "(none)" : doc.GetTitle()));
            Watch(doc);
            return 0;
        }

        private int OnFileNew(object newDoc, int docType, string templateName)
        {
            Log.Write("EVENT FileNewNotify2: type " + docType + ", template " + templateName);
            Watch(newDoc as ModelDoc2);
            return 0;
        }

        private int OnDocumentLoad(string docTitle, string docPath)
        {
            Log.Write("EVENT DocumentLoadNotify2: " + docTitle + " (" + docPath + ")");
            return 0;
        }

        // ---- Actions behind the task pane buttons ----

        internal ModelDoc2 ActiveDoc()
        {
            var doc = _app.ActiveDoc as ModelDoc2;
            if (doc == null) Log.Write("No document is open.");
            return doc;
        }

        // Builds a plate part, an assembly with two plates, and a read-only copy of the part.
        internal void MakeTestFiles()
        {
            var dir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments),
                "6147 Spike Test", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(dir);
            var partTpl = _app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            var asmTpl = _app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly);
            Log.Write("Templates: part " + partTpl + ", assembly " + asmTpl);

            var part = _app.NewDocument(partTpl, 0, 0, 0) as ModelDoc2;
            if (part == null) { Log.Write("NewDocument for the part failed."); return; }
            if (!SelectFirstPlane(part)) { Log.Write("No plane found in the part."); return; }
            part.SketchManager.InsertSketch(true);
            part.SketchManager.CreateCornerRectangle(0, 0, 0, 0.1, 0.05, 0);
            part.SketchManager.InsertSketch(true);
            part.ClearSelection2(true);
            ((Feature)part.FeatureByPositionReverse(0)).Select2(false, 0);
            var extrude = part.FeatureManager.FeatureExtrusion3(true, false, false,
                (int)swEndConditions_e.swEndCondBlind, 0, 0.01, 0, false, false, false, false, 0, 0,
                false, false, false, false, true, true, true, (int)swStartConditions_e.swStartSketchPlane, 0, false);
            Log.Write("Extrude made: " + (extrude != null));

            var partPath = Path.Combine(dir, "6147-27-DT-0101 Test Plate.SLDPRT");
            if (!SaveTo(part, partPath, false)) return;
            var roPath = Path.Combine(dir, "6147-27-DT-0102 Read Only Plate.SLDPRT");
            if (SaveTo(part, roPath, true) && File.Exists(roPath)) new FileInfo(roPath).IsReadOnly = true;

            var asm = _app.NewDocument(asmTpl, 0, 0, 0) as ModelDoc2;
            if (asm == null) { Log.Write("NewDocument for the assembly failed."); return; }
            var a = (AssemblyDoc)asm;
            var opt = (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig;
            var c1 = a.AddComponent5(partPath, opt, "", false, "", 0, 0, 0);
            var c2 = a.AddComponent5(partPath, opt, "", false, "", 0.15, 0, 0);
            Log.Write("Components added: " + (c1 != null) + ", " + (c2 != null));
            SaveTo(asm, Path.Combine(dir, "6147-27-DT-0100 Test Assembly.SLDASM"), false);
            Log.Write("Test files are in " + dir + ". The 0102 part is read only on disk.");
        }

        private static bool SelectFirstPlane(ModelDoc2 doc)
        {
            var f = doc.FirstFeature() as Feature;
            while (f != null)
            {
                if (f.GetTypeName2() == "RefPlane") return f.Select2(false, 0);
                f = f.GetNextFeature() as Feature;
            }
            return false;
        }

        private static bool SaveTo(ModelDoc2 doc, string path, bool copy)
        {
            var errors = 0;
            var warnings = 0;
            var options = (int)swSaveAsOptions_e.swSaveAsOptions_Silent;
            if (copy) options |= (int)swSaveAsOptions_e.swSaveAsOptions_Copy;
            var ok = doc.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion, options, null, null, ref errors, ref warnings);
            Log.Write("Saved " + Path.GetFileName(path) + ": ok " + ok + ", errors " + errors + ", warnings " + warnings);
            return ok;
        }

        internal void ListReferences()
        {
            var doc = ActiveDoc();
            if (doc == null) return;
            var path = doc.GetPathName();
            Log.Write("References of " + doc.GetTitle() + " (" + path + ")");
            if (string.IsNullOrEmpty(path))
            {
                Log.Write("  Not saved yet, so it has no path.");
                return;
            }

            var fromFile = ToStrings(_app.GetDocumentDependencies2(path, true, true, false));
            Log.Write("  GetDocumentDependencies2 (traverse): " + fromFile.Length / 2 + " files");
            for (var i = 0; i + 1 < fromFile.Length; i += 2)
                Log.Write("    " + fromFile[i + 1] + ReadOnlyTag(fromFile[i + 1]));

            var inMemory = ToStrings(doc.Extension.GetDependencies(true, true, false, true, false));
            Log.Write("  Extension.GetDependencies (traverse, broken refs): " + inMemory.Length / 2 + " files");
            for (var i = 0; i + 1 < inMemory.Length; i += 2)
                Log.Write("    " + inMemory[i + 1]);
        }

        private static string ReadOnlyTag(string path)
        {
            try
            {
                return File.Exists(path) && new FileInfo(path).IsReadOnly ? "  [read only]" : "";
            }
            catch { return ""; }
        }

        private static string[] ToStrings(object o)
        {
            if (o is string[] s) return s;
            if (o is object[] a) return a.Select(x => x?.ToString() ?? "").ToArray();
            return new string[0];
        }

        internal void ReadProperty()
        {
            var doc = ActiveDoc();
            if (doc == null) return;
            var mgr = doc.Extension.CustomPropertyManager[""];
            var res = mgr.Get6(PropName, false, out var val, out var resolved, out var wasResolved, out var linked);
            Log.Write("Read " + PropName + ": result " + (swCustomInfoGetResult_e)res + ", value '" + val +
                      "', resolved '" + resolved + "'");
            var names = mgr.GetNames() as object[];
            Log.Write("  File level properties: " + (names == null ? "(none)" : string.Join(", ", names)));
        }

        internal void WriteProperty(string value)
        {
            var doc = ActiveDoc();
            if (doc == null) return;
            var mgr = doc.Extension.CustomPropertyManager[""];
            var res = mgr.Add3(PropName, (int)swCustomInfoType_e.swCustomInfoText, value,
                (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            Log.Write("Write " + PropName + " = '" + value + "': result " + (swCustomInfoAddResult_e)res +
                      ", document dirty " + doc.GetSaveFlag());
        }

        internal void ExportPreviews()
        {
            var doc = ActiveDoc();
            if (doc == null) return;
            var dir = Path.Combine(Log.Folder, "export");
            Directory.CreateDirectory(dir);
            var name = Path.GetFileNameWithoutExtension(doc.GetTitle());
            foreach (var ext in new[] { ".png", ".glb" })
            {
                var target = Path.Combine(dir, name + ext);
                // The glTF exporter swaps spaces in the file name for underscores.
                var underscored = Path.Combine(dir, Path.GetFileName(target).Replace(' ', '_'));
                if (File.Exists(target)) File.Delete(target);
                if (File.Exists(underscored)) File.Delete(underscored);
                var errors = 0;
                var warnings = 0;
                var started = DateTime.Now;
                var ok = doc.Extension.SaveAs3(target, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)(swSaveAsOptions_e.swSaveAsOptions_Silent | swSaveAsOptions_e.swSaveAsOptions_Copy),
                    null, null, ref errors, ref warnings);
                var secs = (DateTime.Now - started).TotalSeconds;
                if (!File.Exists(target) && File.Exists(underscored))
                {
                    Log.Write("  SOLIDWORKS wrote " + Path.GetFileName(underscored) + " instead, renaming it");
                    File.Move(underscored, target);
                }
                var info = File.Exists(target) ? new FileInfo(target).Length + " bytes" : "no file";
                Log.Write("SaveAs3 " + ext + ": ok " + ok + ", errors " + errors + ", warnings " + warnings +
                          ", " + info + ", " + secs.ToString("0.0") + " s, " + target + Magic(target));
            }
            Log.Write("Document path after export: " + doc.GetPathName());
        }

        // GLB files start with "glTF", PNG files with 0x89 "PNG".
        private static string Magic(string path)
        {
            if (!File.Exists(path)) return "";
            var b = new byte[4];
            using (var f = File.OpenRead(path)) f.Read(b, 0, 4);
            if (b[0] == (byte)'g' && b[1] == (byte)'l' && b[2] == (byte)'T' && b[3] == (byte)'F') return ", header glTF";
            if (b[0] == 0x89 && b[1] == (byte)'P') return ", header PNG";
            return ", header " + BitConverter.ToString(b);
        }

        // Proves we can offer check out on a read-only file and make it saveable without reopening.
        internal void OfferCheckOut(DocWatch w)
        {
            var path = w.Doc.GetPathName();
            var answer = System.Windows.Forms.MessageBox.Show(
                Path.GetFileName(path) + " is read only. Check it out so you can save your changes?",
                "6147 Spike", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question);
            Log.Write("Check out? answer: " + answer);
            if (answer != System.Windows.Forms.DialogResult.Yes) return;
            try
            {
                var fi = new FileInfo(path);
                if (fi.IsReadOnly) fi.IsReadOnly = false;
                var ok = w.Doc.SetReadOnlyState(false);
                Log.Write("Made file writable on disk. SetReadOnlyState(false) returned " + ok +
                          ", IsOpenedReadOnly now " + w.Doc.IsOpenedReadOnly());
            }
            catch (Exception ex)
            {
                Log.Error("OfferCheckOut", ex);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Frc6147.Pdm.AddIn
{
    // Turns a vendor STEP file into one standalone part, or draws a simple hardware fit model.
    // Used by the Add a part button and by scripts/Update-Library.ps1, which starts its own SOLIDWORKS with Start.
    public sealed class LibraryCad : IDisposable
    {
        private readonly SldWorks sw;
        private readonly bool own;
        private readonly bool interconnect;
        private readonly int saveAsPart;
        private readonly int assemblyMapping;
        private const int Silent = (int)swSaveAsOptions_e.swSaveAsOptions_Silent;

        internal LibraryCad(SldWorks app, bool ownSession)
        {
            sw = app;
            own = ownSession;
            interconnect = sw.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect);
            saveAsPart = sw.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions);
            assemblyMapping = sw.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping);
            sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect, false);
            sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions,
                (int)swSaveAsmAsPartOptions_e.swSaveAsmAsPart_AllComponents);
            sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping,
                (int)swImportNeutralAssemblyStructureMapping_e.swImportNeutralAssemblyStructureMapping_MultibodyPart);
        }

        // A separate SOLIDWORKS session for admin scripts. Dispose closes it.
        public static LibraryCad Start(string exe) => new LibraryCad(SwSession.Start(exe), true);

        public void Dispose()
        {
            sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect, interconnect);
            sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions, saveAsPart);
            sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping, assemblyMapping);
            if (own) sw.ExitApp();
        }

        // Sizes in mm. screw and rivet: shank diameter, length, head diameter, head height.
        // nut, hex, ring, hexbore: outside size, bore (0 for none), thickness. hexbore is round with a hex hole.
        // flange and hexflange: flange diameter, bore, flange thickness, body diameter, body length.
        public string[] Make(string step, string output, string template, string shape, double[] mm, string[] keys, string[] values)
        {
            ModelDoc2 doc = null;
            var opened = new List<string>();
            try
            {
                if (step.Length == 0)
                {
                    doc = (ModelDoc2)sw.NewDocument(template, 0, 0, 0);
                    if (doc == null) throw new InvalidOperationException("Could not open the part template.");
                    opened.Add(doc.GetTitle());
                    Draw(doc, shape, mm.Select(n => n / 1000.0).ToArray());
                }
                else
                {
                    int error = 0;
                    var data = (ImportStepData)sw.GetImportFileData(step);
                    if (data != null) data.MapConfigurationData = false;
                    doc = (ModelDoc2)sw.LoadFile4(step, "r", data, ref error);
                    if (doc == null || error != 0) throw new InvalidOperationException("STEP import error " + error);
                    opened.Add(doc.GetTitle());
                    if (doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        Save(doc, output);
                        Close(opened);
                        if (own) sw.CloseAllDocuments(true);
                        doc = Open(output, swDocumentTypes_e.swDocPART, false);
                        opened.Add(doc.GetTitle());
                    }
                }
                var part = doc as PartDoc;
                if (part == null || !(part.GetBodies2((int)swBodyType_e.swAllBodies, false) is object[]))
                    throw new InvalidOperationException("The part has no geometry.");
                var manager = doc.Extension.CustomPropertyManager[""];
                for (var i = 0; i < keys.Length; i++)
                    if (manager.Add3(keys[i], (int)swCustomInfoType_e.swCustomInfoText, values[i],
                        (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd) != 0)
                        throw new InvalidOperationException("Could not save " + keys[i]);
                doc.ForceRebuild3(false);
                Save(doc, output);
                opened.Add(doc.GetTitle());
                var dependencies = sw.GetDocumentDependencies2(output, true, false, false) as object[];
                if (dependencies != null && dependencies.Length != 0)
                    throw new InvalidOperationException("The part still has external references.");
                return (string[])doc.GetConfigurationNames();
            }
            finally
            {
                Close(opened);
                if (own) sw.CloseAllDocuments(true);
            }
        }

        private void Close(List<string> titles)
        {
            foreach (var t in titles.Distinct()) sw.CloseDoc(t);
            titles.Clear();
        }

        private static void Draw(ModelDoc2 doc, string shape, double[] size)
        {
            switch (shape)
            {
                case "screw":
                case "rivet":
                    Extrude(doc, size[0], 0, size[1], false, false, false);
                    Extrude(doc, size[2], 0, size[3], true, false, false);
                    break;
                case "nut":
                case "hex":
                    Extrude(doc, size[0], size[1], size[2], false, true, false);
                    break;
                case "ring":
                    Extrude(doc, size[0], size[1], size[2], false, false, false);
                    break;
                case "hexbore":
                    Extrude(doc, size[0], size[1], size[2], false, false, true);
                    break;
                case "flange":
                case "hexflange":
                    var hexBore = shape == "hexflange";
                    Extrude(doc, size[0], size[1], size[2], false, false, hexBore);
                    Extrude(doc, size[3], size[1], size[4], true, false, hexBore);
                    break;
                default:
                    throw new InvalidOperationException("Unknown hardware shape " + shape);
            }
        }

        private static void Hexagon(SketchManager sketch, double across)
        {
            var radius = across / 2 / Math.Cos(Math.PI / 6);
            for (int i = 0; i < 6; i++)
            {
                var a = i * Math.PI / 3;
                var b = (i + 1) * Math.PI / 3;
                sketch.CreateLine(radius * Math.Cos(a), radius * Math.Sin(a), 0, radius * Math.Cos(b), radius * Math.Sin(b), 0);
            }
        }

        private static void Extrude(ModelDoc2 doc, double diameter, double bore, double depth, bool reverse, bool hex, bool hexBore)
        {
            var plane = (Feature)doc.FirstFeature();
            while (plane != null && plane.GetTypeName2() != "RefPlane") plane = (Feature)plane.GetNextFeature();
            doc.ClearSelection2(true);
            if (plane == null || !plane.Select2(false, 0)) throw new InvalidOperationException("No sketch plane.");
            var sketch = doc.SketchManager;
            sketch.InsertSketch(true);
            if (hex) Hexagon(sketch, diameter);
            else sketch.CreateCircleByRadius(0, 0, 0, diameter / 2);
            if (bore > 0)
            {
                if (hexBore) Hexagon(sketch, bore);
                else sketch.CreateCircleByRadius(0, 0, 0, bore / 2);
            }
            sketch.InsertSketch(true);
            doc.ClearSelection2(true);
            ((Feature)doc.FeatureByPositionReverse(0)).Select2(false, 0);
            if (doc.FeatureManager.FeatureExtrusion3(true, false, reverse, 0, 0, depth, 0,
                false, false, false, false, 0, 0, false, false, false, false,
                true, true, true, 0, 0, false) == null)
                throw new InvalidOperationException("Could not extrude the hardware profile.");
        }

        private static void Save(ModelDoc2 doc, string path)
        {
            int error = 0, warning = 0;
            if (!doc.Extension.SaveAs3(path, 0, Silent, null, null, ref error, ref warning) || error != 0)
                throw new InvalidOperationException("SOLIDWORKS save error " + error + " for " + Path.GetFileName(path));
        }

        private ModelDoc2 Open(string path, swDocumentTypes_e kind, bool readOnly)
        {
            int error = 0, warning = 0;
            int flags = (int)swOpenDocOptions_e.swOpenDocOptions_Silent;
            if (readOnly) flags |= (int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly;
            var model = sw.OpenDoc6(path, (int)kind, flags, "", ref error, ref warning);
            if (model == null || error != 0) throw new InvalidOperationException("SOLIDWORKS open error " + error);
            return model;
        }

        // The website picture and 3D view for a saved part: { png, glb }, either may be null.
        public string[] Previews(string part, string outDir)
        {
            if (!own) throw new InvalidOperationException("Previews are made by check in inside SOLIDWORKS.");
            sw.Visible = true;
            var host = new SwHost(sw, System.Windows.Threading.Dispatcher.CurrentDispatcher);
            try
            {
                var made = host.MakePreviews(part, outDir, false);
                return new[] { made?.Png, made?.Glb };
            }
            finally { sw.CloseAllDocuments(true); }
        }

        public void MakeAssembly(string path, string template, string[] components)
        {
            try
            {
                var doc = (ModelDoc2)sw.NewDocument(template, 0, 0, 0);
                var assembly = (AssemblyDoc)doc;
                for (int i = 0; i < components.Length; i++)
                {
                    Open(components[i], swDocumentTypes_e.swDocPART, true);
                    int error = 0;
                    sw.ActivateDoc3(doc.GetTitle(), true, 0, ref error);
                    if (assembly.AddComponent5(components[i], 0, "", false, "", i * 0.15, 0, 0) == null)
                        throw new InvalidOperationException("Could not insert " + components[i]);
                }
                Save(doc, path);
            }
            finally { sw.CloseAllDocuments(true); }
        }

        public void CheckAssembly(string path, string[] expected)
        {
            try
            {
                var doc = (AssemblyDoc)Open(path, swDocumentTypes_e.swDocASSEMBLY, true);
                doc.ResolveAllLightWeightComponents(false);
                var found = ((object[])doc.GetComponents(true)).Cast<Component2>().ToArray();
                if (found.Length != expected.Length || found.Any(p => p.IsSuppressed() || p.GetModelDoc2() == null) ||
                    !new HashSet<string>(found.Select(p => p.GetPathName()), StringComparer.OrdinalIgnoreCase).SetEquals(expected))
                    throw new InvalidOperationException("The assembly did not load all parts from the second clone.");
            }
            finally { sw.CloseAllDocuments(true); }
        }
    }
}

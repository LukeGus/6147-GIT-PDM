using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public sealed class LibraryCad : IDisposable
{
    private readonly SldWorks sw;
    private readonly int saveAsPart;
    private readonly int assemblyMapping;
    private readonly bool interconnect;
    private const int Silent = (int)swSaveAsOptions_e.swSaveAsOptions_Silent;

    public LibraryCad(string addinPath, string exe)
    {
        var addin = Assembly.LoadFrom(addinPath);
        sw = (SldWorks)addin.GetType("Frc6147.Pdm.AddIn.SwSession")
            .GetMethod("Start").Invoke(null, new object[] { exe });
        interconnect = sw.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect);
        saveAsPart = sw.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions);
        assemblyMapping = sw.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping);
        sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect, false);
        sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions,
            (int)swSaveAsmAsPartOptions_e.swSaveAsmAsPart_AllComponents);
        sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping,
            (int)swImportNeutralAssemblyStructureMapping_e.swImportNeutralAssemblyStructureMapping_MultibodyPart);
    }

    public void Dispose()
    {
        sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect, interconnect);
        sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions, saveAsPart);
        sw.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swImportNeutralAssemblyStructureMapping, assemblyMapping);
        sw.ExitApp();
    }

    public string[] Make(string step, string output, string template, string shape, double[] mm,
        string[] keys, string[] values)
    {
        ModelDoc2 doc = null;
        try
        {
            if (step.Length == 0)
            {
                doc = (ModelDoc2)sw.NewDocument(template, 0, 0, 0);
                if (doc == null) throw new InvalidOperationException("Could not open the part template.");
                var size = mm.Select(n => n / 1000.0).ToArray();
                if (shape == "screw" || shape == "rivet")
                {
                    Extrude(doc, size[0], 0, size[1], false, false);
                    Extrude(doc, size[2], 0, size[3], true, false);
                }
                else
                    Extrude(doc, size[0], size[1], size[2], false, shape == "nut");
            }
            else
            {
                int error = 0;
                var data = (ImportStepData)sw.GetImportFileData(step);
                if (data != null) data.MapConfigurationData = false;
                doc = (ModelDoc2)sw.LoadFile4(step, "r", data, ref error);
                if (doc == null || error != 0) throw new InvalidOperationException("STEP import error " + error);
                if (doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    Save(doc, output);
                    sw.CloseAllDocuments(true);
                    doc = Open(output, swDocumentTypes_e.swDocPART, false);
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
            var dependencies = sw.GetDocumentDependencies2(output, true, false, false) as object[];
            if (dependencies != null && dependencies.Length != 0)
                throw new InvalidOperationException("The part still has external references.");
            return (string[])doc.GetConfigurationNames();
        }
        finally { sw.CloseAllDocuments(true); }
    }

    private static void Extrude(ModelDoc2 doc, double diameter, double bore, double depth, bool reverse, bool hex)
    {
        var plane = (Feature)doc.FirstFeature();
        while (plane != null && plane.GetTypeName2() != "RefPlane") plane = (Feature)plane.GetNextFeature();
        doc.ClearSelection2(true);
        if (plane == null || !plane.Select2(false, 0)) throw new InvalidOperationException("No sketch plane.");
        var sketch = doc.SketchManager;
        sketch.InsertSketch(true);
        var radius = diameter / 2;
        if (hex)
        {
            radius /= Math.Cos(Math.PI / 6);
            for (int i = 0; i < 6; i++)
            {
                var a = i * Math.PI / 3;
                var b = (i + 1) * Math.PI / 3;
                sketch.CreateLine(radius * Math.Cos(a), radius * Math.Sin(a), 0,
                    radius * Math.Cos(b), radius * Math.Sin(b), 0);
            }
        }
        else sketch.CreateCircleByRadius(0, 0, 0, radius);
        if (bore > 0) sketch.CreateCircleByRadius(0, 0, 0, bore / 2);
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

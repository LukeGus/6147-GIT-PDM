using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public static class CadTemplateBuilder
{
    private const int NoOption = (int)swUserPreferenceOption_e.swDetailingNoOptionSpecified;
    private const int Paper = (int)swDwgPaperSizes_e.swDwgPaperAsize;

    public static void Run(Assembly addin, string exe, string output, string standardBom, string verificationPdf)
    {
        var launcher = addin.GetType("Frc6147.Pdm.AddIn.SwSession").GetMethod("Start");
        var sw = (SldWorks)launcher.Invoke(null, new object[] { exe, null, System.Threading.CancellationToken.None });
        var preference = (int)swUserPreferenceStringValue_e.swFileLocationsMaterialDatabases;
        var materialFolders = sw.GetUserPreferenceStringValue(preference);
        try
        {
            sw.SetUserPreferenceStringValue(preference, output + ";" + materialFolders);
            Build(sw, output, standardBom, verificationPdf);
        }
        finally
        {
            sw.SetUserPreferenceStringValue(preference, materialFolders);
            sw.ExitApp();
        }
    }

    private static void Build(SldWorks sw, string output, string standardBom, string verificationPdf)
    {
        sw.Visible = true;
        var part = New(sw, swUserPreferenceStringValue_e.swDefaultTemplatePart);
        var partTemplate = Path.Combine(output, "6147 Part.prtdot");
        Save(part, partTemplate);
        sw.CloseDoc(part.GetTitle());
        var assembly = New(sw, swUserPreferenceStringValue_e.swDefaultTemplateAssembly);
        var assemblyTemplate = Path.Combine(output, "6147 Assembly.asmdot");
        Save(assembly, assemblyTemplate);
        // Empty files made from the templates. The website hands them out with a new number and name.
        SaveBlank(sw, partTemplate, Path.Combine(output, "6147 New Part.sldprt"), Path.Combine(output, "6147 New Part.sldprt.blank"));
        SaveBlank(sw, assemblyTemplate, Path.Combine(output, "6147 New Assembly.sldasm"), Path.Combine(output, "6147 New Assembly.sldasm.blank"));

        var drawing = New(sw, swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
        var drawingDoc = (DrawingDoc)drawing;
        var sheet = (Sheet)drawingDoc.GetCurrentSheet();
        Require(drawingDoc.SetupSheet5(sheet.GetName(), Paper, (int)swDwgTemplates_e.swDwgTemplateNone,
            1, 1, false, "", 0, 0, "", true), "set the ANSI A sheet");
        drawingDoc.EditTemplate();
        drawing.SketchManager.CreateLine(.0127, .0127, 0, .2667, .0127, 0);
        drawing.SketchManager.CreateLine(.2667, .0127, 0, .2667, .2032, 0);
        drawing.SketchManager.CreateLine(.2667, .2032, 0, .0127, .2032, 0);
        drawing.SketchManager.CreateLine(.0127, .2032, 0, .0127, .0127, 0);
        drawing.SketchManager.CreateLine(.122, .061, 0, .2667, .061, 0);
        drawing.SketchManager.CreateLine(.122, .0127, 0, .122, .061, 0);
        var notes = new[]
        {
            AddNote(drawing, "6147 TONKABOTS", .129, .055),
            AddNote(drawing, "Name: $PRPSHEET:\"Name\"", .129, .048),
            AddNote(drawing, "Number: $PRPSHEET:\"Number\"", .129, .040),
            AddNote(drawing, "Material: $PRPSHEET:\"Material\"", .129, .032),
            AddNote(drawing, "Designer: $PRPSHEET:\"Designer\"", .129, .025),
            AddNote(drawing, "Revision: $PRPSHEET:\"Revision\"", .129, .018),
            AddNote(drawing, "Scale: $PRP:\"SW-Sheet Scale\"", .216, .018)
        };
        var titleBlock = sheet.InsertTitleBlock(notes.Select(note => new DispatchWrapper(note)).ToArray());
        Require(titleBlock != null, "define the title block");
        titleBlock.SetExtents(.122, .0127, .2667, .061);
        sheet.SheetFormatVisible = true;
        drawingDoc.EditSheet();
        var format = Path.Combine(output, "6147 ANSI A.slddrt");
        Require(sheet.SaveFormat(format), "save the sheet format");
        var drawingTemplate = Path.Combine(output, "6147 Drawing.drwdot");
        Save(drawing, drawingTemplate);
        sw.CloseDoc(drawing.GetTitle());

        var sample = Path.Combine(Path.GetTempPath(), "6147 BOM " + Guid.NewGuid().ToString("N") + ".sldprt");
        var sampleAssembly = Path.ChangeExtension(sample, ".sldasm");
        part = (ModelDoc2)sw.NewDocument(partTemplate, 0, 0, 0);
        try
        {
            foreach (var name in new[] { "Number", "Name", "Process", "Designer" })
            {
                var properties = part.Extension.CustomPropertyManager[""];
                properties.Add3(name, (int)swCustomInfoType_e.swCustomInfoText, name + " sample",
                    (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            }
            SetProperty(part, "Material", "PETG");
            SetProperty(part, "Revision", "A");
            var partDoc = (PartDoc)part;
            string appliedDatabase;
            foreach (var material in new[] { "6061-T6", "PETG" })
            {
                partDoc.SetMaterialPropertyName2("", "6147 Materials.sldmat", material);
                var applied = partDoc.GetMaterialPropertyName2("", out appliedDatabase);
                Require(applied == material, "apply " + material + " (found '" + applied + "' in '" + appliedDatabase + "')");
            }
            AddSampleShape(part);
            Save(part, sample);
            VerifyDrawing(sw, drawingTemplate, sample, verificationPdf);
            int error = 0;
            sw.ActivateDoc3(assembly.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref error);
            Require(((AssemblyDoc)assembly).AddComponent5(sample, 0, "", false, "", 0, 0, 0) != null, "insert the BOM sample part");
            var configuration = ((Configuration)assembly.GetActiveConfiguration()).Name;
            var bom = (TableAnnotation)assembly.Extension.InsertBomTable4(standardBom, 0, 1,
                (int)swBomType_e.swBomType_TopLevelOnly, configuration, false, 0, false, false);
            Require(bom != null, "insert the sample BOM");
            var columns = new[] { "Number", "Name", "Qty", "Process" };
            while (bom.ColumnCount < columns.Length)
                Require(bom.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_Last,
                    0, columns[bom.ColumnCount], (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth),
                    "add a BOM column");
            for (int i = 0; i < bom.ColumnCount; i++)
            {
                object property;
                int status;
                if (bom.GetColumnType3(i, false, out property, out status) !=
                    (int)swTableColumnTypes_e.swBomTableColumnType_Quantity) continue;
                if (i != 2)
                    Require(bom.MoveColumn(i, (int)swTableItemInsertPosition_e.swTableItemInsertPosition_Before, 2),
                        "move BOM quantity");
                break;
            }
            for (int i = 0; i < columns.Length; i++)
            {
                var name = columns[i];
                if (name != "Qty")
                {
                    var status = bom.SetColumnType3(i,
                        (int)swTableColumnTypes_e.swBomTableColumnType_CustomProperty, false, name);
                    Require(status == (int)swColumnTypeStatus_e.swColumnTypeStatus_Success, "link BOM column " + name + " (" + status + ")");
                }
                Require(bom.SetColumnTitle2(i, name, false), "name the BOM column " + name);
            }
            var bomPath = Path.Combine(output, "6147 BOM.sldbomtbt");
            Require(bom.SaveAsTemplate(bomPath), "save the BOM template");
            Save(assembly, sampleAssembly);
            VerifyBom(sw, drawingTemplate, sampleAssembly, configuration, bomPath, columns);
        }
        finally
        {
            sw.CloseDoc(assembly.GetTitle());
            sw.CloseDoc(part.GetTitle());
            if (File.Exists(sample)) File.Delete(sample);
            if (File.Exists(sampleAssembly)) File.Delete(sampleAssembly);
        }
    }

    private static void SetProperty(ModelDoc2 doc, string name, string value)
    {
        Require(doc.Extension.CustomPropertyManager[""].Add3(name, (int)swCustomInfoType_e.swCustomInfoText,
            value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue) == 0, "set " + name);
    }

    private static void AddSampleShape(ModelDoc2 doc)
    {
        var plane = (Feature)doc.FirstFeature();
        while (plane != null && plane.GetTypeName2() != "RefPlane") plane = (Feature)plane.GetNextFeature();
        Require(plane != null && plane.Select2(false, 0), "select the sample sketch plane");
        doc.SketchManager.InsertSketch(true);
        doc.SketchManager.CreateCornerRectangle(0, 0, 0, .03, .02, 0);
        doc.SketchManager.InsertSketch(true);
        doc.ClearSelection2(true);
        ((Feature)doc.FeatureByPositionReverse(0)).Select2(false, 0);
        Require(doc.FeatureManager.FeatureExtrusion3(true, false, false, 0, 0, .005, 0, false, false,
            false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false) != null, "extrude the sample part");
    }

    private static void VerifyDrawing(SldWorks sw, string template, string sample, string verificationPdf)
    {
        var doc = (ModelDoc2)sw.NewDocument(template, Paper, 0, 0);
        Require(doc != null, "reopen the drawing template");
        try
        {
            var drawing = (DrawingDoc)doc;
            var sheet = (Sheet)drawing.GetCurrentSheet();
            double width = 0, height = 0;
            Require(sheet.GetSize(ref width, ref height) == Paper &&
                Math.Abs(width - .2794) < .0001 && Math.Abs(height - .2159) < .0001, "verify the letter-size sheet");
            Require(drawing.Create3rdAngleViews2(sample), "create drawing views");
            var sheetView = (View)drawing.GetFirstView();
            sheet.CustomPropertyView = ((View)sheetView.GetNextView()).Name;
            doc.ForceRebuild3(false);
            if (!string.IsNullOrEmpty(verificationPdf)) Save(doc, verificationPdf);
            var block = sheet.TitleBlock;
            Require(block != null, "reload the title block");
            var notes = ((object[])block.GetNotes()).OfType<Note>().Select(n => n.GetText()).ToList();
            foreach (var text in new[] { "Number: Number sample", "Name: Name sample", "Material: PETG",
                "Designer: Designer sample", "Revision: A" })
                Require(notes.Contains(text), "resolve the title block text " + text + " (found " + string.Join(", ", notes) + ")");
        }
        finally { sw.CloseDoc(doc.GetTitle()); }
    }

    private static void VerifyBom(SldWorks sw, string template, string sample, string configuration, string bomPath, string[] columns)
    {
        var doc = (ModelDoc2)sw.NewDocument(template, Paper, 0, 0);
        Require(doc != null, "open an assembly drawing");
        try
        {
            var drawing = (DrawingDoc)doc;
            Require(drawing.Create3rdAngleViews2(sample), "create sample assembly views");
            var view = (View)((View)drawing.GetFirstView()).GetNextView();
            var loaded = (TableAnnotation)view.InsertBomTable4(false, .025, .18, (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopLeft,
                (int)swBomType_e.swBomType_TopLevelOnly, configuration, bomPath, false, 0, false);
            Require(loaded != null && loaded.ColumnCount == columns.Length && loaded.RowCount == 2, "load the BOM in an assembly drawing");
            for (int i = 0; i < columns.Length; i++)
            {
                Require(loaded.GetColumnTitle2(i, false) == columns[i], "read the BOM column " + columns[i]);
                var expected = columns[i] == "Qty" ? "1" : columns[i] + " sample";
                Require(loaded.DisplayedText2[1, i, false] == expected, "read the BOM value " + expected);
            }
        }
        finally { sw.CloseDoc(doc.GetTitle()); }
    }

    private static ModelDoc2 New(SldWorks sw, swUserPreferenceStringValue_e key)
    {
        var doc = (ModelDoc2)sw.NewDocument(sw.GetUserPreferenceStringValue((int)key), Paper, 0, 0);
        Require(doc != null, "open the default " + key.ToString().Replace("swDefaultTemplate", "").ToLowerInvariant());
        Require(doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swUnitSystem,
            NoOption, (int)swUnitSystem_e.swUnitSystem_IPS), "set IPS units");
        Require(doc.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingDimensionStandard,
            NoOption, (int)swDetailingStandard_e.swDetailingStandardANSI), "set the ANSI drafting standard");
        return doc;
    }

    private static Note AddNote(ModelDoc2 doc, string text, double x, double y)
    {
        doc.ClearSelection2(true);
        var note = (Note)doc.InsertNote(text);
        Require(note != null && ((Annotation)note.GetAnnotation()).SetPosition2(x, y, 0), "place " + text);
        note.PropertyLinkedText = text;
        var annotation = (Annotation)note.GetAnnotation();
        var format = (TextFormat)annotation.GetTextFormat(0);
        format.CharHeightInPts = text == "6147 TONKABOTS" ? 12 : 9;
        format.LineLength = x > .2 ? .040 : .130;
        Require(annotation.SetTextFormat(0, false, format), "set note text size");
        return note;
    }

    // Saved under a plain name, then renamed, so the vault keeps it as a normal file and not as a part.
    private static void SaveBlank(SldWorks sw, string template, string saveAs, string target)
    {
        var doc = (ModelDoc2)sw.NewDocument(template, 0, 0, 0);
        Require(doc != null, "make a file from " + Path.GetFileName(template));
        Save(doc, saveAs);
        sw.CloseDoc(doc.GetTitle());
        File.Move(saveAs, target);
    }

    private static void Save(ModelDoc2 doc, string path)
    {
        int errors = 0, warnings = 0;
        Require(doc.Extension.SaveAs3(path, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
            null, null, ref errors, ref warnings) && File.Exists(path), "save " + Path.GetFileName(path) + " (" + errors + ")");
    }

    private static void Require(bool ok, string action)
    {
        if (!ok) throw new InvalidOperationException("SOLIDWORKS could not " + action + ".");
    }
}

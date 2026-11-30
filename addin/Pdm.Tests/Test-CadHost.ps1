# Run from Windows PowerShell with SOLIDWORKS installed. Test files stay under TEMP.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts/Lib.psm1') -Force
Import-PdmConfig | Out-Null
$build = Join-Path $repo 'addin/Pdm.AddIn/bin/Release/net48'
$output = Join-Path ([IO.Path]::GetTempPath()) ('6147-cad-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($output) | Out-Null
$redist = Join-Path (Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)) 'api\redist'
$refs = @((Join-Path $redist 'SolidWorks.Interop.sldworks.dll'), (Join-Path $redist 'SolidWorks.Interop.swconst.dll'), (Join-Path $build 'Frc6147.Pdm.Core.dll'))
foreach ($dll in $refs) { [Reflection.Assembly]::LoadFrom($dll) | Out-Null }
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName PresentationFramework
$refs += [Windows.Window].Assembly.Location
$refs += [Windows.PresentationSource].Assembly.Location
$refs += [System.Xaml.XamlReader].Assembly.Location
$refs += [Windows.Threading.Dispatcher].Assembly.Location
$refs += [Linq.Enumerable].Assembly.Location
$refs += Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'netstandard.dll'
$refs += 'Microsoft.CSharp.dll'
Add-Type -ReferencedAssemblies $refs -TypeDefinition @'
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Diagnostics;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

public static class CadHostTest {
    public static void Run(string build, string output, string exe, string templates) {
        var addin = Assembly.LoadFrom(Path.Combine(build, "Frc6147.Pdm.AddIn.dll"));
        var sw = (SldWorks)addin.GetType("Frc6147.Pdm.AddIn.SwSession").GetMethod("Start").Invoke(null, new object[] { exe, null, System.Threading.CancellationToken.None });
        var materialPref = (int)swUserPreferenceStringValue_e.swFileLocationsMaterialDatabases;
        var materialLocations = sw.GetUserPreferenceStringValue(materialPref);
        try {
            sw.Visible = true;
            var type = Assembly.LoadFrom(Path.Combine(build, "Frc6147.Pdm.AddIn.dll")).GetType("Frc6147.Pdm.AddIn.SwHost", true);
            var host = (ICadHost)Activator.CreateInstance(type, sw, Dispatcher.CurrentDispatcher);
            type.GetProperty("VaultRoot").SetValue(host, output);
            type.GetProperty("TeamMaterialDatabase").SetValue(host, Path.Combine(templates, "6147 Materials.sldmat"));
            Directory.CreateDirectory(Path.Combine(output, ".pdm"));
            File.WriteAllText(Path.Combine(output, ".pdm", "materials.json"),
                "[{\"name\":\"Rehearsal PETG\",\"kind\":\"print\",\"densityKgM3\":850,\"filament\":\"PETG\",\"printSettings\":\"15% infill\"}]");
            Action<string, object[]> call = (name, args) => type.GetMethod(name).Invoke(host, args);
            var part = Path.Combine(output, "Plate.SLDPRT");
            var asm = Path.Combine(output, "Frame.SLDASM");
            var drawing = Path.Combine(output, "Plate.SLDDRW");
            var copy = Path.Combine(output, "Copy.SLDPRT");
            Action<swUserPreferenceStringValue_e,string,string> create = (pref, file, model) =>
                call("NewDocument", new object[] { sw.GetUserPreferenceStringValue((int)pref), file, model, null });
            create(swUserPreferenceStringValue_e.swDefaultTemplatePart, part, null);
            var doc = (ModelDoc2)sw.ActiveDoc;
            var plane = (Feature)doc.FirstFeature();
            while (plane != null && plane.GetTypeName2() != "RefPlane") plane = (Feature)plane.GetNextFeature();
            if (plane == null || !plane.Select2(false, 0)) throw new Exception("No sketch plane.");
            doc.SketchManager.InsertSketch(true);
            doc.SketchManager.CreateCornerRectangle(0, 0, 0, 0.10, 0.05, 0);
            doc.SketchManager.InsertSketch(true);
            doc.ClearSelection2(true);
            ((Feature)doc.FeatureByPositionReverse(0)).Select2(false, 0);
            if (doc.FeatureManager.FeatureExtrusion3(true,false,false,0,0,0.01,0,false,false,false,false,0,0,false,false,false,false,true,true,true,0,0,false) == null)
                throw new Exception("Could not make the test plate.");
            host.WriteProperties(part, new Dictionary<string,string> { { "Name", "Test plate" } });
            var config = ((Configuration)doc.GetActiveConfiguration()).Name;
            doc.Extension.CustomPropertyManager[config].Add3("Process", (int)swCustomInfoType_e.swCustomInfoText, "3D print",
                (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            var info = host.Describe(part);
            if (info.Properties["Name"] != "Test plate" || info.Configurations.Single().Properties["Process"] != "3D print")
                throw new Exception("The data card values did not round trip.");
            var rules = new VaultRules();
            rules.Lists["Material"] = new List<string> { "HDPE", "PLA" };
            rules.Properties.Add(new VaultRules.PropertyRule { Name = "Name", AppliesTo = new List<string> { "part" } });
            rules.Properties.Add(new VaultRules.PropertyRule { Name = "Material", Level = "configuration", Type = "list",
                List = "Material", AppliesTo = new List<string> { "part" } });
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (sender, args) => {
                var window = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(p => p.RootVisual).OfType<Window>()
                    .FirstOrDefault(w => w.Title.StartsWith("Data card"));
                if (window == null) return;
                timer.Stop();
                var panel = (DockPanel)window.Content;
                var tabs = panel.Children.OfType<TabControl>().Single();
                var fields = tabs.Items.Cast<TabItem>().Select(t => (StackPanel)((ScrollViewer)t.Content).Content).ToArray();
                fields[0].Children.OfType<TextBox>().Single().Text = "Edited on the data card";
                fields[1].Children.OfType<ComboBox>().Single().SelectedItem = "Rehearsal PETG";
                fields[1].Children.OfType<TextBox>().Single(t => !t.IsReadOnly).Text = 0.40.ToString();
                panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
            if (!((IDataCardHost)host).EditCard(part, "Plate.SLDPRT", rules, info, "Tester")) throw new Exception("Card canceled.");
            info = host.Describe(part);
            if (info.Properties["Name"] != "Edited on the data card" || info.Configurations.Single().Properties["Material"] != "Rehearsal PETG" ||
                !info.Configurations.Single().MeasuredMass || Math.Abs(info.Mass.Value - 0.4) > 0.00001)
                throw new Exception("Card edits did not reach SOLIDWORKS.");
            call("ExportShop", new object[] { part, output, "Plate A", info, null });
            var bodies = (object[])((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, true);
            var face = (Face2)((object[])((Body2)bodies[0]).GetFaces())[0];
            if (!((Entity)face).Select4(false, null)) throw new Exception("Could not select the DXF face.");
            info.Configurations.Single().Properties["Process"] = "CNC router";
            call("ExportShop", new object[] { part, output, "Router A", info, null });
            create(swUserPreferenceStringValue_e.swDefaultTemplateAssembly, asm, null);
            call("InsertComponent", new object[] { part });
            host.SaveAll(new[] { asm });
            var assemblyInfo = host.Describe(asm);
            if (!assemblyInfo.References.Any(r => r.FullPath == part)) throw new Exception("Missing inserted part.");
            if (Math.Abs(assemblyInfo.Mass.Value - 0.4) > 0.00001) throw new Exception("The measured mass did not reach the assembly.");
            host.WriteProperties(part, new Dictionary<string, string> { { "Name",
                "Competition robot battery hold down with adjustment slots and an unusually long name for print verification" } });
            call("NewDocument", new object[] { Path.Combine(templates, "6147 Drawing.drwdot"), drawing, part, null });
            var drawingDoc = (DrawingDoc)sw.ActiveDoc;
            var sheetView = (View)drawingDoc.GetFirstView();
            for (var view = sheetView.GetNextView() as View; view != null; view = view.GetNextView() as View)
            {
                var bounds = (double[])view.GetOutline();
                if (bounds[0] < .012 || bounds[1] < .061 || bounds[2] > .267 || bounds[3] > .205)
                    throw new Exception("A model view is outside the drawing area: " + string.Join(",", bounds));
            }
            var title = (TitleBlock)((Sheet)drawingDoc.GetCurrentSheet()).TitleBlock;
            foreach (var note in ((object[])title.GetNotes()).OfType<Note>())
            {
                var box = (double[])note.GetExtent();
                if (box[3] > .267) throw new Exception("Title text runs off the sheet: " + note.GetText());
            }
            call("ExportShop", new object[] { drawing, output, "Drawing A", null, null });
            call("CopyCad", new object[] { part, copy });
            call("CloseClean", new object[] { asm });
            call("RepointClosed", new object[] { asm, part, copy });
            if (!host.Describe(asm).References.Any(r => r.FullPath == copy)) throw new Exception("Assembly still uses the source.");
            var sheet = Path.Combine(output, "Sheet.SLDPRT");
            create(swUserPreferenceStringValue_e.swDefaultTemplatePart, sheet, null);
            var sheetDoc = (ModelDoc2)sw.ActiveDoc;
            plane = (Feature)sheetDoc.FirstFeature();
            while (plane != null && plane.GetTypeName2() != "RefPlane") plane = (Feature)plane.GetNextFeature();
            if (plane == null || !plane.Select2(false, 0)) throw new Exception("No sheet sketch plane.");
            sheetDoc.SketchManager.InsertSketch(true);
            sheetDoc.SketchManager.CreateCornerRectangle(0, 0, 0, 0.07, 0.04, 0);
            sheetDoc.ClearSelection2(true);
            var bend = sheetDoc.FeatureManager.CreateCustomBendAllowance();
            bend.KFactor = 0.5;
            if (sheetDoc.FeatureManager.InsertSheetMetalBaseFlange2(0.002,false,0.002,0.02,0.01,false,0,0,1,bend,false,0,0.0001,0.0001,0.5,true,false,true,true) == null)
                throw new Exception("Could not make the sheet metal test part.");
            host.SaveAll(new[] { sheet });
            var sheetInfo = host.Describe(sheet);
            sheetInfo.Configurations.Single().Properties["Process"] = "Laser";
            call("ExportShop", new object[] { sheet, output, "Laser A", sheetInfo, null });
            foreach (var ext in new[] { "*.step", "*.stl", "*.pdf", "*.dxf" })
                if (!Directory.GetFiles(output, ext).Any(p => new FileInfo(p).Length > 0)) throw new Exception("Missing " + ext);
            var historic = Directory.CreateDirectory(Path.Combine(output, "history")).FullName;
            File.Copy(asm, Path.Combine(historic, Path.GetFileName(asm)));
            File.Copy(copy, Path.Combine(historic, Path.GetFileName(copy)));
            var old = (SldWorks)type.GetMethod("OpenHistorical").Invoke(host, new object[] { Path.Combine(historic, Path.GetFileName(asm)),
                Path.GetFileName(asm), output });
            try {
                if (old.GetProcessID() == sw.GetProcessID() || !((ModelDoc2)old.ActiveDoc).IsOpenedReadOnly())
                    throw new Exception("The old version is not isolated and read-only.");
            } finally { old.ExitApp(); }
        } finally { sw.SetUserPreferenceStringValue(materialPref, materialLocations); sw.ExitApp(); }
    }
}
'@
$exe = Join-Path (Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)) 'SLDWORKS.exe'
[CadHostTest]::Run($build, $output, $exe, (Join-Path $repo 'vault-seed/templates'))
Write-Output "CAD checks passed. Files: $output"

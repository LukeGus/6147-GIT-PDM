using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Frc6147.Pdm.AddIn;
using Frc6147.Pdm.AddIn.Ui;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;

namespace Frc6147.Pdm.CadTests
{
    internal static partial class Program
    {
        private static async Task RehearsalUiChecks(PdmApp app, PdmPane pane, SldWorks sw, Vault vault, string folder)
        {
            var host = app.Host;
            var settingsFile = Path.Combine(vault.Root, ".pdm", "settings.json");
            var original = File.ReadAllBytes(settingsFile);
            var current = File.ReadAllText(settingsFile);
            var older = Regex.Replace(current, "\"swVersion\"\\s*:\\s*\\d+", "\"swVersion\": " + (host.Year - 1));
            Check(current != older, "Set the test clone's team version one year below this SOLIDWORKS version");
            try
            {
                File.WriteAllText(settingsFile, older);
                var versionApp = new PdmApp(sw, Ui, vault.Settings);
                try
                {
                    versionApp.Start();
                    for (var i = 0; i < 60 && versionApp.Message?.Kind != MessageKind.Warning; i++)
                        await Task.Delay(250);
                    Check(versionApp.Message?.Text.Contains("This PC has SOLIDWORKS " + host.Year) == true,
                        "The task pane warned that this SOLIDWORKS version is newer than the test vault allows");
                }
                finally { versionApp.Dispose(); }
            }
            finally { File.WriteAllBytes(settingsFile, original); }

            var outside = Path.Combine(Path.GetDirectoryName(vault.Root), "Outside Rehearsal Plate.SLDPRT");
            host.NewDocument(await vault.ApprovedTemplateAsync("prtdot", default), outside, null);
            MakePlate((ModelDoc2)sw.ActiveDoc);
            host.SaveAll(new[] { outside });
            var frame = vault.Full(folder + "/G14 Rehearsal Assembly.SLDASM");
            host.NewDocument(await vault.ApprovedTemplateAsync("asmdot", default), frame, null);
            app.Watch((ModelDoc2)sw.ActiveDoc);
            var warned = false;
            _answer = window =>
                warned |= Controls<TextBlock>(window).Any(t => t.Text == "This part is not in the vault");
            try
            {
                host.InsertComponent(outside);
                for (var i = 0; i < 40 && !warned; i++) await Task.Delay(250);
                Check(warned, "SOLIDWORKS showed the outside-vault warning after a real component insert");
            }
            finally { _answer = null; }
            host.SaveAll(new[] { frame });

            var vendorFolder = vault.Settings.LibraryDir + "/Electronics";
            var library = await vault.Portal.TreeAsync(vendorFolder, default);
            var vendorPaths = library.Files.Select(file => file.File.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var windowForDrag = new Window
            {
                Title = "6147 Library Rehearsal",
                Width = 370,
                Height = 500,
                Left = 25,
                Top = 85,
                Topmost = true,
                Content = pane.View
            };
            try
            {
                sw.Visible = true;
                windowForDrag.Show();
                await pane.Library(vendorFolder);
                Console.WriteLine("ACTION Drag a REV library item from 6147 Library Rehearsal into the SOLIDWORKS assembly.");
                var expires = DateTime.UtcNow.AddMinutes(4);
                while (windowForDrag.IsVisible && DateTime.UtcNow < expires)
                {
                    if (sw.ActiveDoc is AssemblyDoc assembly && assembly.GetComponents(false) is object[] entries &&
                        entries.Cast<Component2>().Any(c => vendorPaths.Contains(vault.ToVault(c.GetPathName()) ?? "")))
                    {
                        Check(true, "A library component appeared in the real SOLIDWORKS assembly");
                        host.SaveAll(new[] { frame });
                        return;
                    }
                    await Task.Delay(250);
                }
                throw new TimeoutException("The library drag was not observed.");
            }
            finally { windowForDrag.Close(); }
        }
    }
}

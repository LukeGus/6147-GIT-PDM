using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Controls;
using Frc6147.Pdm.AddIn;
using Frc6147.Pdm.AddIn.Ui;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;

namespace Frc6147.Pdm.CadTests
{
    internal static partial class Program
    {
        private static Dimension Depth(ModelDoc2 part) => part.IParameter("D1@Boss-Extrude1") ??
            throw new InvalidOperationException("The test part has no extrusion depth.");

        private static bool HasDepth(ModelDoc2 part, double depth) => Math.Abs(Depth(part).SystemValue - depth) < 0.000001;

        private static void ChangeDepth(ModelDoc2 part, double depth)
        {
            Depth(part).SystemValue = depth;
            part.ForceRebuild3(false);
            part.SetSaveFlag();
        }

        private static void Tailscale(string operation)
        {
            var exe = System.Environment.GetEnvironmentVariable("PDM_G12_TAILSCALE");
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) throw new InvalidOperationException("Use the Windows CAD test script.");
            using (var process = Process.Start(new ProcessStartInfo(exe, operation) { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (!process.WaitForExit(15000) || process.ExitCode != 0)
                    throw new InvalidOperationException("Tailscale could not finish " + operation + ".");
            }
        }

        private static async Task<bool> PortalReachable(Vault vault)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) })
            {
                try
                {
                    using (var response = await http.GetAsync(vault.Settings.PortalUrl.TrimEnd('/') + "/api/health"))
                        return response.IsSuccessStatusCode;
                }
                catch (HttpRequestException) { return false; }
                catch (TaskCanceledException) { return false; }
            }
        }

        private static async Task HandsOn(PdmApp app, SldWorks sw, Vault vault, string exe, string subsystem, string folder)
        {
            var host = app.Host;
            var pane = new PdmPane(app, false);
            var label = "G12 Handoff " + Guid.NewGuid().ToString("n").Substring(0, 8);
            var partNumber = await vault.Portal.ReserveNumberAsync(subsystem, "part", label, default);
            var assemblyNumber = await vault.Portal.ReserveNumberAsync(subsystem, "assembly", label, default);
            var part = DesignRules.NamedFile(folder, partNumber, label, "part");
            var assembly = DesignRules.NamedFile(folder, assemblyNumber, label, "assembly");
            var partFile = vault.Full(part);
            var assemblyFile = vault.Full(assembly);
            host.NewDocument(await vault.ApprovedTemplateAsync("prtdot", default), partFile, null);
            MakePlate((ModelDoc2)sw.ActiveDoc);
            host.SaveAll(new[] { partFile });
            host.NewDocument(await vault.ApprovedTemplateAsync("asmdot", default), assemblyFile, null);
            host.InsertComponent(partFile);
            host.SaveAll(new[] { assemblyFile });
            var error = await app.CheckInAsync(new CheckInRequest { Files = { assembly }, Comment = "Make " + label });
            Check(error == null, "A checked in the real test assembly and part: " + error);
            host.CloseClean(assemblyFile);
            host.CloseClean(partFile);

            using (var peer = new PdmSession(vault.Settings, "second", "cadtest"))
            using (var windowsPeer = await WindowsPeer.Start(exe, folder))
            {
                Vault second = null;
                SldWorks secondSw = null;
                SwHost secondHost = null;
                try
                {
                    string peerName;
                    if (windowsPeer == null)
                    {
                        second = peer.OpenVault(new NoCadHost(), Path.Combine(Path.GetDirectoryName(vault.Root), "second-vault"));
                        await VaultSetup.CloneAsync(second, new List<string> { folder }, null, default);
                        secondSw = SwSession.Start(exe);
                        secondHost = new SwHost(secondSw, Ui) { VaultRoot = second.Root };
                        second.Host = secondHost;
                        Check((await second.CheckOutAsync(new[] { part }, null, default)).Ok, "B checked out the part");
                        peerName = second.Me;
                    }
                    else
                    {
                        peerName = await windowsPeer.Call("lock", part);
                        Check(!string.IsNullOrEmpty(peerName), "B checked out the part");
                    }
                    await app.RefreshAsync(true);
                    host.Open(assemblyFile);
                    var openAssembly = (AssemblyDoc)sw.ActiveDoc;
                    var component = ((object[])openAssembly.GetComponents(true)).Cast<Component2>().Single();
                    var aPart = (ModelDoc2)component.GetModelDoc2();
                    Check(aPart.IsOpenedReadOnly() && HasDepth(aPart, 0.006), "A loaded the original 6 mm part read-only in the assembly");
                    app.Watch(aPart);
                    var lockedMessage = false;
                    _answer = window =>
                    {
                        if (Controls<TextBlock>(window).Any(t => t.Text.Contains("is checked out by " + peerName))) lockedMessage = true;
                    };
                    var originalBytes = PreviewQueue.LfsOid(partFile);
                    ChangeDepth(aPart, 0.007);
                    for (var i = 0; i < 20 && !lockedMessage; i++) await Task.Delay(250);
                    _answer = null;
                    Check(lockedMessage && originalBytes == PreviewQueue.LfsOid(partFile), "A's edit triggered the read-only dialog naming B and left disk unchanged");
                    host.BeforeFilesChange(new[] { partFile });
                    host.AfterFilesChange(new[] { partFile });

                    if (windowsPeer != null)
                        Check(await windowsPeer.Call("edit", part) == "ok", "B saved and checked in the 9 mm geometry");
                    else
                    {
                        secondHost.Open(second.Full(part));
                        ChangeDepth((ModelDoc2)secondSw.ActiveDoc, 0.009);
                        second.Host.SaveAll(new[] { second.Full(part) });
                        var peerSent = await second.CheckInAsync(new CheckInRequest { Files = { part }, Comment = "Set the test plate to 9 mm" }, null, default);
                        Check(peerSent.Ok && !peerSent.Queued, "B saved and checked in the 9 mm geometry");
                    }
                    await app.GetLatestAsync();
                    Check(host.OpenDocs().ContainsKey(assemblyFile) && HasDepth((ModelDoc2)component.GetModelDoc2(), 0.009),
                        "A's open assembly updated from 6 mm to 9 mm through Get latest");

                    Check((await vault.CheckOutAsync(new[] { part }, null, default)).Ok, "A checked out the part before going offline");
                    var beforeOffline = PreviewQueue.LfsOid(partFile);
                    Check(await PortalReachable(vault), "The private portal answered before disconnecting Tailscale");
                    try
                    {
                        Tailscale("down");
                        Check(!(await PortalReachable(vault)), "The private portal stopped answering with Tailscale disconnected");
                        ChangeDepth((ModelDoc2)component.GetModelDoc2(), 0.012);
                        host.SaveAll(new[] { partFile });
                        Check(beforeOffline != PreviewQueue.LfsOid(partFile) && !((ModelDoc2)component.GetModelDoc2()).GetSaveFlag(),
                            "A saved the 12 mm edit locally while disconnected");
                    }
                    finally { Tailscale("up"); }
                    for (var i = 0; i < 10 && !await PortalReachable(vault); i++) await Task.Delay(1000);
                    Check(await PortalReachable(vault), "The private portal answered after reconnecting Tailscale");
                    error = await app.CheckInAsync(new CheckInRequest { Files = { part }, Comment = "Send the 12 mm offline edit" });
                    Check(error == null, "A checked in the offline edit after reconnecting: " + error);
                    if (windowsPeer != null)
                        Check(PreviewQueue.LfsOid(partFile) == await windowsPeer.Call("refresh", part),
                            "B downloaded the exact saved bytes and opened the 12 mm result in SOLIDWORKS");
                    else
                    {
                        var updated = await second.GetLatestAsync(null, default);
                        Check(updated.Ok && !updated.Queued && PreviewQueue.LfsOid(partFile) == PreviewQueue.LfsOid(second.Full(part)),
                            "B downloaded the exact saved part bytes");
                        secondHost.Open(second.Full(part));
                        Check(HasDepth((ModelDoc2)secondSw.ActiveDoc, 0.012), "B opened the 12 mm result in SOLIDWORKS");
                    }
                }
                finally { secondSw?.ExitApp(); }
            }
            GC.KeepAlive(pane);
        }
    }
}

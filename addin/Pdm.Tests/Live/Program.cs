using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Frc6147.Pdm.AddIn;
using Frc6147.Pdm.AddIn.Ui;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Frc6147.Pdm.CadTests
{
    internal static partial class Program
    {
        private static readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;
        private static Action<Window> _answer;
        private sealed class InterruptUpload : System.Net.Http.DelegatingHandler
        {
            private int _uploads;
            public InterruptUpload() : base(new System.Net.Http.HttpClientHandler()) { }
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct)
            {
                if (request.Method == System.Net.Http.HttpMethod.Put && request.RequestUri.AbsolutePath.Contains("/done/") && ++_uploads == 2)
                    return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
                    {
                        Content = new System.Net.Http.StringContent("Test upload interruption")
                    });
                return base.SendAsync(request, ct);
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Ui));
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background,
                (s, e) => AnswerForms(), Ui);
            var task = Run(args);
            var frame = new DispatcherFrame();
            task.ContinueWith(t => Ui.BeginInvoke(new Action(() => frame.Continue = false)));
            Dispatcher.PushFrame(frame);
            timer.Stop();
            try { task.GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static IEnumerable<T> Controls<T>(DependencyObject parent) where T : DependencyObject
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                if (child is T found) yield return found;
                foreach (var item in Controls<T>(child)) yield return item;
            }
        }

        private static void AnswerForms()
        {
            foreach (var w in PresentationSource.CurrentSources.Cast<PresentationSource>().Select(s => s.RootVisual).OfType<Window>().ToList())
            {
                if (!w.IsVisible || !w.IsEnabled) continue;
                _answer?.Invoke(w);
                var action = Controls<Button>(w).FirstOrDefault(b => b.IsDefault && b.IsEnabled);
                if (action != null) action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }

        private static void Check(bool passed, string message)
        {
            if (!passed) throw new Exception(message);
            Console.WriteLine("PASS " + message);
        }

        private static void MakePlate(ModelDoc2 doc)
        {
            var plane = (Feature)doc.FirstFeature();
            while (plane != null && plane.GetTypeName2() != "RefPlane") plane = (Feature)plane.GetNextFeature();
            Check(plane != null && plane.Select2(false, 0), "Select the plane for the test plate");
            doc.SketchManager.InsertSketch(true);
            doc.SketchManager.CreateCornerRectangle(0, 0, 0, .05, .04, 0);
            doc.SketchManager.InsertSketch(true);
            doc.ClearSelection2(true);
            ((Feature)doc.FeatureByPositionReverse(0)).Select2(false, 0);
            Check(doc.FeatureManager.FeatureExtrusion3(true, false, false, 0, 0, .006, 0, false, false,
                false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false) != null, "Build the test plate");
        }

        private static string DefaultTemplate(SldWorks sw, string kind) =>
            sw.GetUserPreferenceStringValue((int)(kind == "drawing" ? swUserPreferenceStringValue_e.swDefaultTemplateDrawing :
                swUserPreferenceStringValue_e.swDefaultTemplateAssembly));

        private static async Task<ReleaseInfo> WaitForPackage(Vault vault, long id, string packageStatus)
        {
            var until = Stopwatch.StartNew();
            while (until.Elapsed < TimeSpan.FromMinutes(10))
            {
                var release = (await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + id + "/releases", default))?.FirstOrDefault();
                if (release?.PackageStatus == packageStatus) return release;
                await Task.Delay(1000);
            }
            throw new TimeoutException("Manufacturing package did not reach " + packageStatus + ".");
        }

        private static async Task<FileDetail> Indexed(Vault vault, string path)
        {
            for (int i = 0; i < 30; i++)
            {
                var file = await vault.Portal.FileByPathAsync(path, default);
                if (file?.File != null && !file.File.Deleted) return file;
                await Task.Delay(1000);
            }
            throw new Exception("Index did not find " + path);
        }

        private static void CheckAssembly(string exe, Vault vault, string frame, IEnumerable<string> parts)
        {
            var sw = SwSession.Start(exe);
            try
            {
                var expected = parts.Select(vault.Full).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var host = new SwHost(sw, Ui) { VaultRoot = vault.Root };
                var timer = Stopwatch.StartNew();
                host.Open(vault.Full(frame));
                var assembly = sw.ActiveDoc as AssemblyDoc;
                assembly?.ResolveAllLightWeightComponents(false);
                timer.Stop();
                var actual = assembly?.GetComponents(true) as object[];
                Check(actual != null && actual.Cast<Component2>().All(c => c.GetModelDoc2() != null) &&
                    expected.SetEquals(actual.Cast<Component2>().Select(c => c.GetPathName())),
                    "SOLIDWORKS opened the assembly with all five references inside the second clone");
                Console.WriteLine($"TIME SOLIDWORKS open {timer.Elapsed.TotalSeconds:F2} s");
            }
            finally { sw.ExitApp(); }
        }

        private static async Task CheckPushRefusal(PdmSession session, string temp, string path, string reason)
        {
            var probe = session.OpenVault(new NoCadHost(), Path.Combine(temp, "refusal-" + Guid.NewGuid().ToString("n")));
            await VaultSetup.CloneAsync(probe, new List<string> { VaultPaths.Folder(path) }, null, default);
            var branch = "refs/heads/" + probe.Settings.Branch;
            var before = (await probe.Git.CheckAsync(probe.Root, new[] { "ls-remote", "origin", branch })).Out;
            await probe.Git.CheckAsync(probe.Root, new[] { "rm", "-f", "--", path });
            await probe.Git.CheckAsync(probe.Root, new[] { "commit", "-qm", "Verify that the server refuses this edit" });
            var push = await probe.Git.RunAsync(probe.Root, new[] { "push", "--no-verify", "-o",
                "pdm-client=" + PortalClient.BuildVersion, "origin", "HEAD:" + branch });
            Check(!push.Ok && push.Err.Contains("remote:") && push.Err.Contains(reason) &&
                before == (await probe.Git.CheckAsync(probe.Root, new[] { "ls-remote", "origin", branch })).Out,
                "Server refused a plain Git change to " + VaultPaths.FileName(path) + " because it " + reason);
        }

        private static async Task Benchmark(PdmApp app, SldWorks sw, Vault vault, string exe, string part, string label, string subsystem, string folder)
        {
            var host = app.Host;
            var number = await vault.Portal.ReserveNumberAsync(subsystem, "assembly", label, default);
            var frame = DesignRules.NamedFile(folder, number, label + " Large Assembly", "assembly");
            var path = vault.Full(frame);
            host.NewDocument(await vault.ApprovedTemplateAsync("asmdot", default) ?? DefaultTemplate(sw, "assembly"), path, null);
            var referenceFolder = Path.Combine(Path.GetDirectoryName(vault.Root), "benchmark-components");
            Directory.CreateDirectory(referenceFolder);
            var sourceSize = new FileInfo(part).Length;
            if (sourceSize < 1000000 || sourceSize > 10000000)
                throw new ArgumentException("Choose a real part between 1 and 10 MB for the large assembly test.");
            long bytes = 0;
            var count = 0;
            while (bytes < 47000000 && count < 40)
            {
                var input = Path.Combine(referenceFolder, "Benchmark part " + (++count) + ".SLDPRT");
                File.Copy(part, input);
                host.InsertComponent(input);
                var asm = (AssemblyDoc)sw.ActiveDoc;
                var comp = ((object[])asm.GetComponents(true)).Cast<Component2>().Single(c =>
                    string.Equals(c.GetPathName(), input, StringComparison.OrdinalIgnoreCase));
                if (!comp.MakeVirtual2(false) || !comp.IsVirtual) throw new Exception("Could not embed " + input);
                host.SaveAll(new[] { path });
                bytes = new FileInfo(path).Length;
            }
            host.Finish();
            Check(bytes >= 47000000 && bytes <= 60000000, "Saved a real benchmark assembly of " + bytes + " bytes with " + count + " embedded parts");
            using (var other = new PdmSession(vault.Settings, "second", "cadtest"))
            {
                var peer = other.OpenVault(new NoCadHost(), Path.Combine(Path.GetDirectoryName(vault.Root), "writer-vault"));
                await VaultSetup.CloneAsync(peer, null, null, default);
                var marker = $"{folder}/{label} peer check in.txt";
                var secondsForPeer = 0d;
                var clock = Stopwatch.StartNew();
                var result = await app.CheckInAsync(new CheckInRequest
                {
                    Files = new List<string> { frame }, Comment = label,
                    LocalVersionSaved = async _ =>
                    {
                        var peerClock = Stopwatch.StartNew();
                        File.WriteAllText(peer.Full(marker), "The second user pushed before the open assembly was sent.");
                        var pushed = await peer.CheckInAsync(new CheckInRequest { Files = new List<string> { marker }, Comment = label + " peer" }, null, default);
                        secondsForPeer = peerClock.Elapsed.TotalSeconds;
                        Check(pushed.Ok && !pushed.Queued, "B pushed while A's new assembly was still open");
                    },
                });
                clock.Stop();
                Check(result == null, "Checked in the real large assembly: " + result);
                bytes = new FileInfo(path).Length;
                Console.WriteLine($"TIME large assembly check in {clock.Elapsed.TotalSeconds:F2} s; {bytes} bytes; includes {secondsForPeer:F2} s for B's check in");
                var second = other.OpenVault(new NoCadHost(), Path.Combine(Path.GetDirectoryName(vault.Root), "second-vault"));
                clock.Restart();
                await VaultSetup.CloneAsync(second, new List<string> { folder }, null, default);
                clock.Stop();
                Check(new FileInfo(second.Full(frame)).Length == bytes &&
                    PreviewQueue.LfsOid(second.Full(frame)) == PreviewQueue.LfsOid(path), "B downloaded the same large assembly bytes");
                Check(File.Exists(second.Full(marker)), "Both users' commits were kept");
                Console.WriteLine($"TIME large assembly fresh clone and first download {clock.Elapsed.TotalSeconds:F2} s");
                var reader = SwSession.Start(exe);
                try
                {
                    int errors = 0, warnings = 0;
                    clock.Restart();
                    var doc = reader.OpenDoc6(second.Full(frame), (int)swDocumentTypes_e.swDocASSEMBLY,
                        (int)(swOpenDocOptions_e.swOpenDocOptions_ReadOnly | swOpenDocOptions_e.swOpenDocOptions_Silent), "", ref errors, ref warnings);
                    clock.Stop();
                    var components = (doc as AssemblyDoc)?.GetComponents(true) as object[];
                    Check(errors == 0 && components?.Length == count && components.Cast<Component2>().All(c => c.IsVirtual),
                        "SOLIDWORKS opened the large assembly with all its embedded parts");
                    Console.WriteLine($"TIME large assembly SOLIDWORKS open {clock.Elapsed.TotalSeconds:F2} s");
                }
                finally { reader.ExitApp(); }
            }
        }

        private static async Task ExportSmoke(string executable, string vaultRoot, string path, bool cancelExport)
        {
            var root = Path.Combine(Path.GetTempPath(), "pdm-export-smoke-" + Guid.NewGuid().ToString("N"));
            var snapshotRoot = Path.Combine(root, "snapshot");
            var exports = Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void CopySnapshot(string relative)
            {
                if (!seen.Add(relative)) return;
                var source = VaultPaths.ToFull(vaultRoot, relative);
                var dest = VaultPaths.ToFull(snapshotRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(source, dest);
                new FileInfo(dest).IsReadOnly = true;
                var meta = VaultPaths.ToFull(vaultRoot, VaultPaths.MetaFor(relative));
                if (!File.Exists(meta)) return;
                using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(meta)))
                    foreach (var reference in doc.RootElement.GetProperty("references").EnumerateArray())
                        CopySnapshot(reference.GetProperty("path").GetString());
            }

            CopySnapshot(path);
            var worker = new CadExportWorker();
            var snapshot = VaultPaths.ToFull(snapshotRoot, path);
            var mainSessions = Process.GetProcessesByName("SLDWORKS").Select(p => p.Id).ToHashSet();
            if (cancelExport)
            {
                using (var cancellation = new CancellationTokenSource())
                {
                    var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var running = worker.Run(executable, snapshot, path, vaultRoot, (viewer, host) =>
                    {
                        started.TrySetResult(viewer.GetProcessID());
                        Thread.Sleep(TimeSpan.FromSeconds(20));
                        return false;
                    }, cancellation.Token);
                    var completed = await Task.WhenAny(started.Task, running, Task.Delay(TimeSpan.FromMinutes(2)));
                    if (completed != started.Task)
                    {
                        cancellation.Cancel();
                        await running;
                        throw new TimeoutException("SOLIDWORKS worker did not open the test snapshot.");
                    }
                    var childId = await started.Task;
                    Check(!mainSessions.Contains(childId), "Worker PID belongs only to the isolated SOLIDWORKS process");
                    cancellation.Cancel();
                    try { await running; throw new Exception("Expected the worker to stop."); }
                    catch (OperationCanceledException) { }
                    for (var i = 0; i < 40 && Process.GetProcessesByName("SLDWORKS").Any(p => p.Id == childId); i++)
                        await Task.Delay(250);
                    var remaining = Process.GetProcessesByName("SLDWORKS").Select(p => p.Id).ToHashSet();
                    Check(!remaining.Contains(childId) && mainSessions.IsSubsetOf(remaining),
                        "Terminating the export worker left the main SOLIDWORKS session open");
                }
                return;
            }

            var elapsed = Stopwatch.StartNew();
            Console.WriteLine("Exporting a read-only copy in " + root);
            var preview = await worker.Run(executable, snapshot, path, vaultRoot, (viewer, host) =>
            {
                Check(!mainSessions.Contains(viewer.GetProcessID()), "CAD export uses a second SOLIDWORKS process");
                var card = host.ReadCardProperties(snapshot);
                Check(card?.Configurations.Count > 0, "Read configuration data from the saved snapshot");
                host.ExportShop(snapshot, exports, "Smoke", card);
                return host.MakePreviews(snapshot, exports);
            }, default);
            Check(Directory.EnumerateFiles(exports, "*.step").Any(p => new FileInfo(p).Length > 0), "Exported STEP from the isolated snapshot");
            Check(preview?.Png != null && File.Exists(preview.Png), "Generated PNG in the isolated SOLIDWORKS process");
            Check(mainSessions.IsSubsetOf(Process.GetProcessesByName("SLDWORKS").Select(p => p.Id)), "Main SOLIDWORKS sessions stayed open");
            Console.WriteLine($"TIME isolated export and preview {elapsed.Elapsed.TotalSeconds:F2} s");
        }

        private static void PaneThemeSmoke()
        {
            foreach (var dark in new[] { false, true })
            {
                var root = Theme.LoadPane();
                root.Resources.MergedDictionaries.Add(Theme.LoadStyles());
                Theme.Apply(root.Resources, dark);
                var surface = ((SolidColorBrush)root.Resources["Surface"]).Color;
                var tree = (TreeView)root.FindName("Tree");
                var search = (TextBox)root.FindName("FileSearch");
                tree.ApplyTemplate();
                search.ApplyTemplate();
                var scroll = (ScrollViewer)tree.Template.FindName("VaultScroll", tree);
                Check(search.MinHeight == 22 && search.Padding.Top == 2, "File search uses the compact input style");
                Check(((SolidColorBrush)scroll.Background).Color == surface, "The file tree uses the current theme background");
                tree.IsEnabled = false;
                Check(((SolidColorBrush)scroll.Background).Color == surface, "The file tree keeps its background when disabled");
            }
        }

        private static async Task Run(string[] args)
        {
            if (args.Length == 1 && args[0] == "pane-theme-smoke")
            {
                PaneThemeSmoke();
                return;
            }
            if (args.Length == 4 && args[0] == "windows-peer")
            {
                await RunWindowsPeer(args[1], args[2], args[3]);
                return;
            }
            if (args.Length == 4 && (args[0] == "export-smoke" || args[0] == "export-cancel-smoke"))
            {
                await ExportSmoke(args[1], args[2], args[3], args[0] == "export-cancel-smoke");
                return;
            }
            var settings = PdmSettings.LoadDefault();
            if (args.Length != 5 || settings.Repo != args[1] || args[1] == args[2] ||
                (args[4] != "hands-on" && args[4] != "ui-checks" && !File.Exists(args[3])))
                throw new ArgumentException("Use Test-CadVault.ps1 with a separate portal test repo and a test plate.");
            var g12 = args[4] == "g12" || args[4] == "benchmark";
            var temp = System.Environment.GetEnvironmentVariable("PDM_DATA_DIR");
            Log.Init(Path.Combine(temp, "logs"), 1, "cadtest");
            var folder = Path.Combine(temp, "vault");
            var sw = SwSession.Start(args[0]);
            var materialPreference = (int)swUserPreferenceStringValue_e.swFileLocationsMaterialDatabases;
            var previousMaterials = sw.GetUserPreferenceStringValue(materialPreference);
            var clockOffset = TimeSpan.Zero;
            var app = new PdmApp(sw, Ui, settings, () => DateTimeOffset.Now + clockOffset,
                new PdmSession(settings, "default", "cadtest", handler: new InterruptUpload()));
            try
            {
                var host = app.Host;
                var v = app.Session.OpenVault(host, folder);
                await VaultSetup.CloneAsync(v, new List<string> { "Library" }, null, default);
                app.Start();
                var pane = new PdmPane(app, false);
                var vault = app.Vault;
                var rules = VaultRules.Load(folder);
                var sub = rules.Subsystems.First(s => s.Code == "DT");
                await VaultSetup.SetFoldersAsync(vault, new List<string> { "Library", settings.LibraryDir, sub.Folder }, null, default);
                if (args[4] == "ui-checks")
                {
                    await RehearsalUiChecks(app, pane, sw, vault, sub.Folder);
                    return;
                }
                if (args[4] == "hands-on")
                {
                    await HandsOn(app, sw, vault, args[0], sub.Code, sub.Folder);
                    return;
                }
                var label = (g12 ? "G12 " : "G10 ") + Guid.NewGuid().ToString("N").Substring(0, 8);
                if (args[4] == "benchmark")
                {
                    await Benchmark(app, sw, vault, args[0], args[3], label, sub.Code, sub.Folder);
                    return;
                }
                var teamTemplates = !string.IsNullOrEmpty(settings.TemplatesRelease);
                string partNumber;
                if (teamTemplates)
                {
                    sw.SetUserPreferenceStringValue(materialPreference, vault.Full(settings.TemplatesDir) + ";" + previousMaterials);
                    _answer = w => {
                        if (w.Title == "New file")
                        {
                            Controls<ComboBox>(w).Single(c => c.Items.Contains(sub.Name)).SelectedItem = sub.Name;
                            Controls<TextBox>(w).Single(box => !box.IsReadOnly).Text = label;
                        }
                        if (w.Title.StartsWith("Data card"))
                        {
                            var tabs = Controls<TabControl>(w).Single();
                            var configuration = (TabItem)tabs.Items[1];
                            var options = Controls<ComboBox>(configuration.Content as DependencyObject).ToList();
                            options.Single(c => c.Items.Contains("PLA")).SelectedItem = "PLA";
                            options.Single(c => c.Items.Contains("3D print")).SelectedItem = "3D print";
                        }
                    };
                    await pane.NewFile();
                    var partDoc = (ModelDoc2)sw.ActiveDoc;
                    // New file no longer opens the data card, so fill it in the way Data card does.
                    if (partDoc != null)
                        host.EditCard(partDoc.GetPathName(), vault.ToVault(partDoc.GetPathName()), rules, host.Describe(partDoc.GetPathName()), app.Me);
                    _answer = null;
                    Check(partDoc != null && rules.NumberFromName(Path.GetFileName(partDoc.GetPathName())) != null &&
                        partDoc.Extension.GetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swUnitSystem,
                            (int)swUserPreferenceOption_e.swDetailingNoOptionSpecified) == (int)swUnitSystem_e.swUnitSystem_IPS,
                        "6147 New file used the approved IPS template: " + app.Message?.Text);
                    partNumber = rules.NumberFromName(Path.GetFileName(partDoc.GetPathName()));
                    var card = host.Describe(partDoc.GetPathName());
                    Check(card.Properties["Number"] == partNumber && card.Properties["Description"] == label &&
                        card.Properties["Subsystem"] == sub.Code && !string.IsNullOrWhiteSpace(card.Properties["Designer"]) &&
                        card.Configurations.Single().Material == "PLA", "New file filled the card and assigned PLA in SOLIDWORKS");
                    MakePlate(partDoc);
                    host.SaveAll(new[] { partDoc.GetPathName() });
                }
                else partNumber = await vault.Portal.ReserveNumberAsync(sub.Code, "part", label, default);
                var topNumber = await vault.Portal.ReserveNumberAsync(sub.Code, "assembly", label, default);
                var path = DesignRules.NamedFile(sub.Folder, partNumber, label, "part");
                var frame = DesignRules.NamedFile(sub.Folder, topNumber, label, "assembly");
                var drawing = DesignRules.NamedFile(sub.Folder, partNumber, label, "drawing");
                var libraryFolder = "Library/" + label;
                var libraryPath = libraryFolder + "/" + partNumber + " Library Test.SLDPRT";
                Directory.CreateDirectory(vault.Full(libraryFolder));
                File.Copy(args[3], vault.Full(libraryPath));
                host.WriteProperties(vault.Full(libraryPath), new Dictionary<string,string> { ["Number"] = partNumber, ["Description"] = "Library Test" });
                var full = vault.Full(path);
                if (!teamTemplates)
                {
                    File.Copy(args[3], full);
                    host.WriteProperties(full, new Dictionary<string,string> { ["Number"] = partNumber, ["Description"] = label });
                }
                var testParts = new List<string>();
                var seedParts = new List<string>();
                var recoveryFolder = sub.Folder + "/" + label + " Recovery";
                if (g12)
                {
                    seedParts = Directory.EnumerateFiles(vault.Full(settings.LibraryDir), "*.sldprt", SearchOption.AllDirectories)
                        .Select(vault.ToVault).Where(p => !p.EndsWith(" Library Test.SLDPRT", StringComparison.OrdinalIgnoreCase)).ToList();
                    Check(seedParts.Count == 2 && seedParts.All(p => !VaultPaths.IsLfsPointer(vault.Full(p))), "Downloaded two real parts from the seeded library");
                    Directory.CreateDirectory(vault.Full(recoveryFolder));
                    for (var i = 1; i <= 2; i++)
                    {
                        var number = await vault.Portal.ReserveNumberAsync(sub.Code, "part", label + " Part " + i, default);
                        var partPath = DesignRules.NamedFile(recoveryFolder, number, label + " pLate " + i, "part");
                        if (i == 1) partPath = Path.ChangeExtension(partPath, ".sLDpRt");
                        File.Copy(args[3], vault.Full(partPath));
                        host.WriteProperties(vault.Full(partPath), new Dictionary<string, string> { ["Number"] = number, ["Description"] = label + " pLate " + i });
                        testParts.Add(partPath);
                    }
                }
                host.NewDocument(await vault.ApprovedTemplateAsync("asmdot", default) ?? DefaultTemplate(sw, "assembly"), vault.Full(frame), null);
                host.InsertComponent(full);
                if (!g12) host.InsertComponent(full);
                foreach (var p in testParts.Concat(seedParts)) host.InsertComponent(vault.Full(p));
                host.SaveAll(new[] { vault.Full(frame) });
                host.NewDocument(await vault.ApprovedTemplateAsync("drwdot", default) ?? DefaultTemplate(sw, "drawing"), vault.Full(drawing), full);
                var stopwatch = Stopwatch.StartNew();
                var error = await app.CheckInAsync(new CheckInRequest { Files = new List<string> { frame, drawing, libraryPath }, Comment = label });
                stopwatch.Stop();
                Check(error == null, "First check in includes all newly referenced parts: " + error);
                if (g12) Console.WriteLine($"TIME check in {stopwatch.Elapsed.TotalSeconds:F2} s; assembly {new FileInfo(vault.Full(frame)).Length} bytes");
                var part = await Indexed(vault, path);
                var asm = await Indexed(vault, frame);
                async Task<Node> NodeFor(string p) {
                    var status = (await vault.StatusAsync(true, default)).Get(p);
                    return new Node { Name = VaultPaths.FileName(p), Path = p, Status = status };
                }
                var partNode = await NodeFor(path);
                var asmNode = await NodeFor(frame);
                await pane.ShowReferences(asmNode, asm.File.Id, true);
                var rows = (StackPanel)pane.View.FindName("ReferenceRows");
                if (g12)
                {
                    Check(rows.Children.OfType<Button>().Count() == 5, "BOM includes three new parts and two library parts");
                    foreach (var p in testParts.Concat(seedParts).Concat(new[] { path, frame, drawing }))
                        Check((await Indexed(vault, p)).Latest.MetaError == null, "Portal indexed a valid card for " + VaultPaths.FileName(p));
                    var previewDue = DateTimeOffset.UtcNow.AddMinutes(3);
                    foreach (var p in testParts.Concat(new[] { path, frame, drawing, libraryPath }))
                    {
                        FileDetail card;
                        while (!(card = await Indexed(vault, p)).Previews.Contains("preview.png") && DateTimeOffset.UtcNow < previewDue)
                            await Task.Delay(TimeSpan.FromSeconds(1));
                        Check(card.Previews.Contains("preview.png") && (p == drawing || card.Previews.Contains("preview.glb")),
                            "Portal has saved previews for " + VaultPaths.FileName(p));
                    }
                }
                else Check(rows.Children.OfType<Button>().Any(b => b.Content.ToString().Contains("Qty 2")), "BOM shows two plates");
                await pane.ShowReferences(partNode, part.File.Id, false);
                Check(rows.Children.OfType<Button>().Count() == 2, "Where used shows the drawing and assembly");
                await pane.Library(libraryFolder);
                var insert = rows.Children.OfType<Button>().Single(b => b.Content is DockPanel);
                var image = ((DockPanel)insert.Content).Children.OfType<Image>().Single();
                for (var i = 0; i < 40 && image.Source == null; i++) await Task.Delay(250);
                Check(image.Source != null, "Library displays the saved preview");
                var spare = Path.Combine(temp, "Insertion.SLDASM");
                host.NewDocument(DefaultTemplate(sw, "assembly"), spare, null);
                insert.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                host.SaveAll(new[] { spare });
                Check(host.DirectDependencies(spare).Contains(vault.Full(libraryPath), StringComparer.OrdinalIgnoreCase), "Click inserts the library model");
                host.CloseClean(spare);
                host.Finish();
                host.CloseClean(vault.Full(drawing));
                host.CloseClean(vault.Full(frame));
                host.CloseClean(full);
                using (var other = new PdmSession(settings, "second", "cadtest"))
                {
                    var second = other.OpenVault(new NoCadHost(), Path.Combine(temp, "second-vault"));
                    stopwatch.Restart();
                    await VaultSetup.CloneAsync(second, new List<string>(), null, default);
                    stopwatch.Stop();
                    if (g12)
                    {
                        Console.WriteLine($"TIME second user fresh clone and first download {stopwatch.Elapsed.TotalSeconds:F2} s");
                        foreach (var p in testParts.Concat(seedParts).Concat(new[] { path, frame, drawing }))
                            Check(new FileInfo(second.Full(p)).IsReadOnly && !VaultPaths.IsLfsPointer(second.Full(p)) &&
                                File.ReadAllBytes(second.Full(p)).SequenceEqual(File.ReadAllBytes(vault.Full(p))),
                                "Second clone has matching read-only CAD for " + VaultPaths.FileName(p));
                        CheckAssembly(args[0], second, frame, testParts.Concat(seedParts).Append(path));
                    }
                    var locked = await second.CheckOutAsync(new[] { frame }, null, default);
                    Check(locked.Ok, "Second user checked out the parent assembly");
                    clockOffset = TimeSpan.FromDays(3);
                    await app.RefreshAsync(true);
                    Check(app.Notices.Any(n => n.Contains(VaultPaths.FileName(frame)) && n.Contains("3 days")), "Pane reports the aged assembly lock");
                    clockOffset = TimeSpan.Zero;
                    _answer = w => { if (w.Title == "Rename or move") Controls<TextBox>(w).First().Text = label + " Blocked"; };
                    await pane.MoveDesign(partNode, part.File.Id);
                    Check(File.Exists(full) && (app.Message?.Text.Contains(other.Auth.Current.Login) == true || !string.IsNullOrEmpty(other.Auth.Current.FullName) && app.Message?.Text.Contains(other.Auth.Current.FullName) == true), "Parent lock blocks rename and identifies its owner");
                    Check((await second.UndoCheckOutAsync(new[] { frame }, null, default)).Ok, "Second user returned the assembly");
                    host.Open(full);
                    var modified = Path.Combine(temp, "Modified plate.SLDPRT");
                    host.CopyCad(full, modified);
                    host.WriteProperties(modified, new Dictionary<string,string> { ["Notes"] = "Checked on the second PC" });
                    host.Finish();
                    Check((await second.CheckOutAsync(new[] { path }, null, default)).Ok, "Second user checked out the plate");
                    if (g12)
                    {
                        var aStatus = (await vault.StatusAsync(true, default)).Get(path);
                        Check(aStatus.Lock.Owner == other.Auth.Current.Login && new FileInfo(full).IsReadOnly,
                            "A sees B as the owner and the file stays read-only");
                        await CheckPushRefusal(app.Session, temp, path, "is checked out by " + other.Auth.Current.Login);
                    }
                    File.Copy(modified, second.Full(path), true);
                    Check((await second.CheckInAsync(new CheckInRequest { Files = new List<string> { path }, Comment = label + " peer change" }, null, default)).Ok,
                        "Second user changed the open plate");
                    await app.RefreshAsync(true);
                    Check(app.Notices.Any(n => n.Contains(VaultPaths.FileName(path)) && n.Contains("newer version")), "Pane reports the open file changed on the server");
                    host.CloseClean(full);
                    await app.GetLatestAsync();
                    // A live event can start an automatic Get latest first. Wait for it to land.
                    for (var i = 0; i < 60 && (await vault.StatusAsync(false, default)).Get(path)?.OutOfDate != false; i++)
                    {
                        await Task.Delay(1000);
                        if (!app.Busy) await app.GetLatestAsync();
                    }
                }
                var moveFolder = g12 ? sub.Folder + "/" + label + " Moved Parts" : sub.Folder;
                Directory.CreateDirectory(vault.Full(moveFolder));
                _answer = w => {
                    if (w.Title == "Rename or move")
                    {
                        var fields = Controls<TextBox>(w).ToList();
                        fields[0].Text = label + " Moved";
                        fields[1].Text = moveFolder;
                    }
                };
                await pane.MoveDesign(partNode, part.File.Id);
                var moved = DesignRules.NamedFile(moveFolder, partNumber, label + " Moved", "part");
                Check(File.Exists(vault.Full(moved)) && !File.Exists(full), "Rename moved the plate: " + app.Message?.Text);
                Check(host.DirectDependencies(vault.Full(frame)).Contains(vault.Full(moved), StringComparer.OrdinalIgnoreCase), "Saved assembly uses moved plate");
                if (g12)
                {
                    using (var other = new PdmSession(settings, "second", "cadtest"))
                    {
                        var second = other.OpenVault(new NoCadHost(), Path.Combine(temp, "second-vault"));
                        Check((await second.GetLatestAsync(null, default)).Ok, "B got latest after the rename");
                        CheckAssembly(args[0], second, frame, testParts.Concat(seedParts).Append(moved));
                    }
                }
                part = await Indexed(vault, moved);
                partNode = await NodeFor(moved);
                _answer = w => {
                    if (w.Title == "Copy design") {
                        Controls<ListBox>(w).Single().SelectAll();
                        Controls<TextBox>(w).Single(box => !box.IsReadOnly).Text = label;
                    }
                };
                await pane.CopyDesign(asmNode);
                var copies = Directory.GetFiles(folder, "*.SLDASM", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == label && !Path.GetFileName(f).StartsWith("~$")).ToList();
                Check(copies.Count == 1, "Copy design created its assembly: " + app.Message?.Text);
                Check(host.DirectDependencies(copies.Single()).All(p => Path.GetDirectoryName(p) == Path.GetDirectoryName(copies.Single())), "Copied assembly uses copied children");
                _answer = w => {
                    if (w.Title.StartsWith("Release ") || w.Title.StartsWith("Revise ")) Controls<TextBox>(w).First().Text = label;
                };
                await pane.Release(partNode, part.File.Id);
                var detail = await Indexed(vault, moved);
                if (g12) Check((await Indexed(vault, drawing)).File.State == "Released", "The drawing is protected by the same release");
                Check(detail.File.State == "Released" && Directory.EnumerateFiles(Path.Combine(vault.DataDir, "shop"), part.File.Id + "-*.json").Any(),
                    "Upload interruption preserved the tagged release and pending package: " + app.Message?.Text);
                Check((await vault.LocksAsync(default)).All(l => l.Path != moved && l.Path != drawing),
                    "The released model and drawing were unlocked before package upload");
                var interruptedPackage = await WaitForPackage(vault, part.File.Id, "NeedsAttention");
                pane.RetryPackage(part.File.Id, interruptedPackage.Id);
                var package = await WaitForPackage(vault, part.File.Id, "Ready");
                var releases = await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + part.File.Id + "/releases", default);
                Check(releases.Count == 1 && releases.Single().ShopFiles.Count == 3, "Retry completed the same release: " + app.Message?.Text);
                Check(package.Id == releases.Single().Id, "Retry completed the original release ID");
                if (teamTemplates)
                {
                    Check(package.Revision == "A", "Released the test part at revision A");
                    host.Open(vault.Full(drawing));
                    var drawingDoc = (DrawingDoc)host.OpenDocs()[vault.Full(drawing)];
                    ((ModelDoc2)drawingDoc).ForceRebuild3(false);
                    var sheet = (Sheet)drawingDoc.GetCurrentSheet();
                    var notes = ((object[])sheet.TitleBlock.GetNotes()).OfType<Note>().Select(n => n.GetText());
                    Check(notes.Contains("Revision: A"), "The SOLIDWORKS title block shows revision A");
                    sw.CloseDoc(((ModelDoc2)drawingDoc).GetTitle());
                }
                foreach (var ext in new[] { ".pdf", ".step", ".stl" })
                {
                    var export = package.ShopFiles.Single(f => f.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
                    using (var req = await vault.Portal.Request(System.Net.Http.HttpMethod.Get, "/releases/" + package.Id +
                        "/done/" + Uri.EscapeDataString(export.Name), default))
                    using (var res = await app.Session.Http.SendAsync(req))
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                    {
                        res.EnsureSuccessStatusCode();
                        var bytes = await res.Content.ReadAsByteArrayAsync();
                        Check(bytes.Length > 0 && BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").Equals(export.Sha256,
                            StringComparison.OrdinalIgnoreCase), "Downloaded and verified " + ext);
                        if (ext == ".pdf") File.WriteAllBytes(Path.Combine(temp, export.Name), bytes);
                    }
                }
                // Work goes on after a release. The open file goes read-only again after the check in.
                var releasedCommit = (await Indexed(vault, moved)).Latest.Commit;
                await app.CheckOutAsync(new[] { moved }, openAfter: false);
                host.Open(vault.Full(moved));
                host.WriteProperties(vault.Full(moved), new Dictionary<string, string> { ["Notes"] = label + " after release" });
                error = await app.CheckInAsync(new CheckInRequest { Files = new List<string> { moved }, Comment = label + " after release" });
                Check(error == null, "A released part can be changed and checked in: " + error);
                var openPart = host.OpenDocs()[vault.Full(moved)];
                Check(openPart.IsOpenedReadOnly(), "The open part is read-only in SOLIDWORKS after the check in");
                sw.CloseDoc(openPart.GetTitle());
                host.Finish();
                FileDetail working = null;
                for (var i = 0; i < 30 && (working == null || working.Latest.Commit == releasedCommit); i++)
                {
                    if (working != null) await Task.Delay(1000);
                    working = await Indexed(vault, moved);
                }
                Check(working.Latest.Commit != releasedCommit && working.File.State == "Released" && working.File.Revision == "A",
                    "The part stays released at A while work goes on");
                _answer = w => {
                    if (w.Title == "File versions") {
                        var boxes = Controls<ComboBox>(w).ToList();
                        boxes[0].SelectedIndex = boxes[0].Items.Count - 1;
                        boxes[1].SelectedIndex = 1;
                    }
                };
                await pane.History(partNode);
                var history = await vault.Portal.HistoryAsync(part.File.Id, default);
                Check(history.First().Comment.StartsWith("Roll back "), "Rollback recorded a new version: " + app.Message?.Text);
                _answer = null;
                partNode = await NodeFor(moved);
                await pane.Delete(partNode, part.File.Id);
                Check(!File.Exists(vault.Full(moved)), "Confirmed delete of a used part: " + app.Message?.Text);
                _answer = w => {
                    if (w.Title == "Deleted files") Controls<ComboBox>(w).First().SelectedItem = moved;
                };
                await pane.History(null);
                Check(File.Exists(vault.Full(moved)), "Restored from Deleted files: " + app.Message?.Text);
                if (g12)
                {
                    _answer = null;
                    await pane.DeleteFolder(new Node { Path = recoveryFolder });
                    Check(testParts.All(p => !File.Exists(vault.Full(p))), "Delete folder removed all CAD files");
                    _answer = w =>
                    {
                        if (w.Title != "Deleted files") return;
                        var boxes = Controls<ComboBox>(w).ToList();
                        boxes[0].SelectedItem = testParts[0];
                        boxes[1].SelectedIndex = 1;
                    };
                    await pane.History(null);
                    Check(testParts.All(p => File.Exists(vault.Full(p)) && File.Exists(vault.Full(VaultPaths.MetaFor(p)))), "Restored the whole folder and its cards");
                    _answer = w => { if (w.Title.StartsWith("Release ")) Controls<TextBox>(w).First().Text = label + " revision B"; };
                    part = await Indexed(vault, moved);
                    await pane.Release(await NodeFor(moved), part.File.Id);
                    foreach (var p in new[] { moved, drawing })
                    {
                        var released = await Indexed(vault, p);
                        Check(released.File.State == "Released" && released.File.Revision == "B", "Revision B is released for " + VaultPaths.FileName(p));
                    }
                }
            }
            finally
            {
                try { app.Dispose(); }
                catch (System.Runtime.InteropServices.COMException) { }
                try
                {
                    sw.SetUserPreferenceStringValue(materialPreference, previousMaterials);
                    sw.ExitApp();
                }
                catch (System.Runtime.InteropServices.COMException) { }
            }
        }
    }
}

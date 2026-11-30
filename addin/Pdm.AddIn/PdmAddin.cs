using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frc6147.Pdm.AddIn.Ui;
using Frc6147.Pdm.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;

[assembly: ComVisible(false)]

namespace Frc6147.Pdm.AddIn
{
    // The add-in SOLIDWORKS loads. Install-Dev.ps1 and Register-Machine.ps1 read the Guid and ProgId from this file.
    [ComVisible(true)]
    [Guid("193F0D89-BCA1-413B-8797-5BE55E1FB0FD")]
    [ProgId("Frc6147.Pdm")]
    // AutoDispatch: SOLIDWORKS calls the menu handlers by name through IDispatch (SetAddinCallbackInfo2).
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class PdmAddin : ISwAddin
    {
        public const string Title = "6147 PDM";

        // Must run before anything from Pdm.Core loads: SOLIDWORKS has no binding redirects for our DLLs.
        static PdmAddin()
        {
            Boot("loaded from " + typeof(PdmAddin).Assembly.Location);
            Resolver.Install();
        }

        // Written before the normal log is set up, so a failed start still leaves a trace.
        internal static void Boot(string text)
        {
            try
            {
                var dir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "6147 PDM", "logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "addin-start.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + text + "\r\n");
            }
            catch { }
        }

        private SldWorks _sw;
        private int _cookie;
        private TaskpaneView _taskPane;
        private PaneHost _host;
        private PdmApp _app;
        private PdmPane _pane;

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            if (System.Environment.GetEnvironmentVariable(SwSession.WorkerVariable) == "1") return false;
            try
            {
                _sw = (SldWorks)ThisSW;
                _cookie = Cookie;
                Boot("ConnectToSW, SOLIDWORKS " + _sw.RevisionNumber());
                Start();
                Boot("started");
                return true;
            }
            catch (Exception ex)
            {
                Boot("ConnectToSW failed: " + ex);
                try { Log.Error("ConnectToSW", ex); } catch { }
                return false;
            }
        }

        private void Start()
        {
            var settings = PdmSettings.LoadDefault();
            Log.Init(settings.LogDir, settings.LogKeepDays, "addin");
            Log.Info("6147 PDM add-in " + typeof(PdmAddin).Assembly.GetName().Version + " in SOLIDWORKS " + _sw.RevisionNumber());

            _sw.SetAddinCallbackInfo2(0, this, _cookie);
            var ui = Dispatcher.CurrentDispatcher;
            _app = new PdmApp(_sw, ui, settings);
            var frame = _sw.Frame() as SolidWorks.Interop.sldworks.Frame;
            if (frame != null) Ask.Owner = new IntPtr(frame.GetHWndx64());

            _pane = new PdmPane(_app, Theme.DarkFor(ThemeNow()));
            _taskPane = _sw.CreateTaskpaneView3(PaneIcons(), Title);
            _host = new PaneHost(_pane.View);
            _host.CreateControl();
            if (!_taskPane.DisplayWindowFromHandlex64(_host.Handle.ToInt64()))
                throw new InvalidOperationException("Could not display the 6147 task pane.");
            _taskPane.TaskPaneActivateNotify += OnPaneActivate;
            if (PaneIsActive()) OnPaneActivate();

            _sw.FileOpenPostNotify += OnFileOpenPost;
            _sw.ActiveModelDocChangeNotify += OnActiveDocChange;
            _sw.FileNewNotify2 += OnFileNew;
            _sw.InterfaceBrightnessThemeChangeNotify += OnThemeChange;
            AddMenus();
            _app.Start();
            if ((settings.Released || !string.IsNullOrEmpty(settings.UpdateCaSha256)) &&
                string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("PDM_SETTINGS")))
            {
                try
                {
                    using (var host = System.Diagnostics.Process.GetCurrentProcess())
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PdmPaths.PdmExe,
                        "update-worker " + host.Id + " " + host.StartTime.ToUniversalTime().Ticks)
                    { UseShellExecute = false, CreateNoWindow = true })) { }
                }
                catch (Exception ex) { Log.Error("Start update check", ex); }
            }
        }

        private int OnPaneActivate()
        {
            _app.Post(() =>
            {
                if (_taskPane != null && PaneIsActive())
                    _host?.FitToPane(new IntPtr((long)((dynamic)_taskPane).GetTaskpaneViewWndx64()));
            });
            return 0;
        }

        // Newer than the 2024 interop the build uses, so these are called late bound.
        private bool PaneIsActive() => (bool)((dynamic)_taskPane).IsActiveTab();

        public bool DisconnectFromSW()
        {
            try
            {
                Log.Info("DisconnectFromSW");
                _sw.FileOpenPostNotify -= OnFileOpenPost;
                _sw.ActiveModelDocChangeNotify -= OnActiveDocChange;
                _sw.FileNewNotify2 -= OnFileNew;
                _sw.InterfaceBrightnessThemeChangeNotify -= OnThemeChange;
                RemoveMenus();
                _pane?.StopCadWork();
                _app?.Dispose();
                if (_taskPane != null) _taskPane.TaskPaneActivateNotify -= OnPaneActivate;
                _taskPane?.DeleteView();
                _host?.Dispose();
                if (_taskPane != null) Marshal.ReleaseComObject(_taskPane);
                _taskPane = null;
                _sw = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            catch (Exception ex) { Log.Error("DisconnectFromSW", ex); }
            return true;
        }

        // ---------------- Theme ----------------

        private int ThemeNow()
        {
            try { return _sw.GetInterfaceBrightnessThemeColors(out _); }
            catch { return (int)swInterfaceBrightnessTheme_e.swInterfaceBrightnessTheme_Dark; }
        }

        private int OnThemeChange(int themeType, ref object colors)
        {
            _app.Post(() =>
            {
                _pane.SetTheme(Theme.DarkFor(themeType));
                _host?.UpdateSurface();
            });
            return 0;
        }

        // The tab icon: the team logo (the portal's logo.png), in the sizes CreateTaskpaneView3 asks for.
        // File names carry the add-in version, so a new build never shows an old cached icon.
        private static string[] PaneIcons()
        {
            var dir = Path.Combine(PdmPaths.LocalAppData, "6147 PDM", "icons");
            Directory.CreateDirectory(dir);
            var version = typeof(PdmAddin).Assembly.GetName().Version.ToString();
            BitmapImage logo;
            using (var s = typeof(PdmAddin).Assembly.GetManifestResourceStream("logo.png"))
            {
                logo = new BitmapImage();
                logo.BeginInit();
                logo.CacheOption = BitmapCacheOption.OnLoad;
                logo.StreamSource = s;
                logo.EndInit();
            }
            var list = new List<string>();
            foreach (var size in new[] { 20, 32, 40, 64, 96, 128 })
            {
                var file = Path.Combine(dir, "logo-" + version + "-" + size + ".png");
                if (!File.Exists(file))
                {
                    var visual = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                    using (var dc = visual.RenderOpen())
                    {
                        // Keep the logo's shape, centered in the square.
                        var scale = Math.Min(size / logo.Width, size / logo.Height);
                        var w = logo.Width * scale;
                        var h = logo.Height * scale;
                        dc.DrawImage(logo, new Rect((size - w) / 2, (size - h) / 2, w, h));
                    }
                    var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(visual);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var fs = File.Create(file)) enc.Save(fs);
                }
                list.Add(file);
            }
            return list.ToArray();
        }

        // ---------------- SOLIDWORKS events ----------------

        private int OnFileOpenPost(string fileName)
        {
            _app.WatchOpenDocs();
            return 0;
        }

        private int OnActiveDocChange()
        {
            _app.Watch(_sw.ActiveDoc as ModelDoc2);
            _app.Post(_pane.ActiveDocumentChanged);
            return 0;
        }

        private int OnFileNew(object newDoc, int docType, string templateName)
        {
            _app.Watch(newDoc as ModelDoc2);
            return 0;
        }

        // ---------------- Right-click menus in the FeatureManager tree and graphics area ----------------

        private static readonly (string Name, string Callback, string Hint)[] Popups =
        {
            ("6147: Check out", nameof(PopupCheckOut), "Check out this file so you can change it"),
            ("6147: Check in", nameof(PopupCheckIn), "Send your changes to the server"),
            ("6147: Undo check out", nameof(PopupUndo), "Go back to the last checked in version"),
            ("6147: Get latest", nameof(PopupGetLatest), "Get the newest files from the server"),
        };

        private static readonly int[] DocTypes =
        {
            (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, (int)swDocumentTypes_e.swDocDRAWING,
        };

        private void AddMenus()
        {
            foreach (var t in DocTypes)
                foreach (var p in Popups)
                {
                    var id = _sw.AddMenuPopupItem3(t, _cookie, (int)swSelectType_e.swSelEVERYTHING, p.Name, p.Callback, "", p.Hint, "");
                    if (id == 0) Log.Warn("Could not add menu item " + p.Name + " for document type " + t);
                }
        }

        private void RemoveMenus()
        {
            if (_sw == null) return;
            foreach (var t in DocTypes)
                foreach (var p in Popups)
                    _sw.RemoveMenuPopupItem2(t, _cookie, (int)swSelectType_e.swSelEVERYTHING, p.Name, p.Callback, "", p.Hint, "");
        }

        // SOLIDWORKS calls these by name, so they must stay public.
        public void PopupCheckOut() => FromSelection(vp => _app.Post(() => _pane.CheckOutFor(vp)));
        public void PopupCheckIn() => FromSelection(vp => _app.Post(() => _pane.OpenCheckInFor(vp)));
        public void PopupUndo() => FromSelection(vp => _app.Post(() => _pane.UndoFor(vp)));
        public void PopupGetLatest() => _app.Post(() => _ = _app.GetLatestAsync());

        private void FromSelection(Action<string> act)
        {
            try
            {
                var full = _app.PathFromSelection();
                var vp = full == null || _app.Vault == null ? null : _app.Vault.ToVault(full);
                if (vp == null)
                {
                    Ask.Tell("Not in the vault", "This file is not in the vault, so it can't be checked in or out. Save it into a folder under " +
                                                 (_app.Vault?.Root ?? "the vault") + " first.");
                    return;
                }
                act(vp);
            }
            catch (Exception ex) { Log.Error("Menu", ex); }
        }
    }

    // Finds our DLLs (Pdm.Core, System.Text.Json and friends) next to this one, at any version.
    internal static class Resolver
    {
        private static bool _done;

        public static void Install()
        {
            if (_done) return;
            _done = true;
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var name = new AssemblyName(e.Name).Name;
                var dir = Path.GetDirectoryName(typeof(Resolver).Assembly.Location);
                var file = Path.Combine(dir, name + ".dll");
                if (!File.Exists(file)) return null;
                var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == name &&
                    string.Equals(SafeLocation(a), file, StringComparison.OrdinalIgnoreCase));
                return loaded ?? Assembly.LoadFrom(file);
            };
        }

        private static string SafeLocation(Assembly a)
        {
            try { return a.Location; } catch { return ""; }
        }
    }
}

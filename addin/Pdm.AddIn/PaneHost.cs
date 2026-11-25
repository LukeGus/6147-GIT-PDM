using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using System.Windows.Interop;
using System.Windows.Media;

namespace Frc6147.Pdm.AddIn
{
    // WinForms control whose handle goes to ITaskpaneView.DisplayWindowFromHandlex64. It holds the WPF pane.
    internal sealed class PaneHost : UserControl
    {
        private readonly FrameworkElement _pane;
        private readonly ElementHost _elementHost;

        public PaneHost(FrameworkElement pane)
        {
            _pane = pane;
            _elementHost = new ElementHost { Dock = DockStyle.Fill };
            UpdateSurface();
            PresentationSource.AddSourceChangedHandler(_pane, OnSourceChanged);
            _elementHost.Child = pane;
            Controls.Add(_elementHost);
        }

        internal void UpdateSurface()
        {
            var surface = ((SolidColorBrush)_pane.FindResource("Surface")).Color;
            // The native host and the WPF target can paint before the pane content.
            BackColor = _elementHost.BackColor = System.Drawing.Color.FromArgb(surface.R, surface.G, surface.B);
            if (_source?.CompositionTarget is HwndTarget target) target.BackgroundColor = surface;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                PresentationSource.RemoveSourceChangedHandler(_pane, OnSourceChanged);
                if (_source != null && !_source.IsDisposed) _source.RemoveHook(KeyboardHook);
                _source = null;
            }
            base.Dispose(disposing);
        }

        internal void FitToPane(IntPtr pane)
        {
            if (IsDisposed || !IsHandleCreated || pane == IntPtr.Zero || !IsChild(pane, Handle)) return;
            var parent = GetParent(Handle);
            if (GetClientRect(parent, out var bounds) && bounds.Right > 0 && bounds.Bottom > 0)
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, bounds.Right, bounds.Bottom, 0x0014);
            PerformLayout();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr child);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect bounds);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        // The task pane treats our window like a dialog and keeps the keys. Answering WM_GETDLGCODE
        // with "want all keys and chars" lets text boxes get typing (found in G1).
        private const int WM_GETDLGCODE = 0x0087;
        private const int DLGC_WANTARROWS = 0x0001;
        private const int DLGC_WANTTAB = 0x0002;
        private const int DLGC_WANTALLKEYS = 0x0004;
        private const int DLGC_WANTCHARS = 0x0080;
        private HwndSource _source;

        private void OnSourceChanged(object sender, SourceChangedEventArgs e)
        {
            if (_source != null && !_source.IsDisposed) _source.RemoveHook(KeyboardHook);
            _source = e.NewSource as HwndSource;
            if (_source == null) return;
            UpdateSurface();
            // Keep WPF's renderer local to the pane when SOLIDWORKS redraws its own windows.
            if (_source.CompositionTarget is HwndTarget target) target.RenderMode = RenderMode.SoftwareOnly;
            _source.AddHook(KeyboardHook);
        }

        private static IntPtr KeyboardHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_GETDLGCODE) return IntPtr.Zero;
            handled = true;
            return new IntPtr(DLGC_WANTARROWS | DLGC_WANTTAB | DLGC_WANTALLKEYS | DLGC_WANTCHARS);
        }
    }
}

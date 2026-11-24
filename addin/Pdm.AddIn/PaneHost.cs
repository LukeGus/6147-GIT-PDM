using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using System.Windows.Interop;

namespace Frc6147.Pdm.AddIn
{
    // WinForms control whose handle goes to ITaskpaneView.DisplayWindowFromHandlex64. It holds the WPF pane.
    internal sealed class PaneHost : UserControl
    {
        public PaneHost(UIElement pane)
        {
            Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = pane });
            if (pane is FrameworkElement fe) fe.Loaded += (s, e) => HookKeyboard(fe);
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

        private void HookKeyboard(FrameworkElement fe)
        {
            if (_source != null) return;
            _source = PresentationSource.FromVisual(fe) as HwndSource;
            _source?.AddHook(KeyboardHook);
        }

        private static IntPtr KeyboardHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_GETDLGCODE) return IntPtr.Zero;
            handled = true;
            return new IntPtr(DLGC_WANTARROWS | DLGC_WANTTAB | DLGC_WANTALLKEYS | DLGC_WANTCHARS);
        }
    }
}

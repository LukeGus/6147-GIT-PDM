using System;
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

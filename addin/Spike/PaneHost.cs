using System;
using System.Windows.Forms;
using System.Windows.Forms.Integration;

namespace Frc6147.PdmSpike
{
    // WinForms control whose window handle goes to ITaskpaneView.DisplayWindowFromHandlex64.
    // It holds the WPF pane through an ElementHost.
    internal sealed class PaneHost : UserControl
    {
        private static PaneHost _current;

        public PaneHost(SpikeAddin addin)
        {
            _current = this;
            var host = new ElementHost { Dock = DockStyle.Fill, Child = new SpikePane(addin) };
            Controls.Add(host);
        }

        // Runs an action on the UI thread after the current SOLIDWORKS event returns.
        public static void Post(Action action)
        {
            var c = _current;
            if (c == null || !c.IsHandleCreated) return;
            c.BeginInvoke(new Action(() =>
            {
                try { action(); } catch (Exception ex) { Log.Error("Post", ex); }
            }));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _current == this) _current = null;
            base.Dispose(disposing);
        }
    }
}

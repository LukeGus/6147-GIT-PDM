using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Frc6147.PdmSpike
{
    // The WPF task pane, built in code. Buttons for each spike feature and a live log.
    internal sealed class SpikePane : UserControl
    {
        private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(31, 95, 191));
        private readonly SpikeAddin _addin;
        private readonly ListBox _log = new ListBox();
        private readonly TextBox _value = new TextBox { Text = "hello from 6147", Margin = new Thickness(0, 4, 0, 8) };

        public SpikePane(SpikeAddin addin)
        {
            _addin = addin;
            Background = Brushes.White;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;

            var root = new DockPanel { Margin = new Thickness(12) };
            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);

            top.Children.Add(new TextBlock { Text = "6147 PDM spike", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            top.Children.Add(new TextBlock { Text = "Test build. Each button works on the open file.", Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });

            top.Children.Add(MakeButton("Make test files", false, () => _addin.MakeTestFiles()));
            top.Children.Add(MakeButton("List references", true, () => _addin.ListReferences()));
            top.Children.Add(MakeButton("Save PNG and GLB", false, () => _addin.ExportPreviews()));

            top.Children.Add(new TextBlock { Text = "Value for property " + SpikeAddin.PropName, Margin = new Thickness(0, 8, 0, 0) });
            top.Children.Add(_value);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var read = MakeButton("Read property", false, () => _addin.ReadProperty());
            var write = MakeButton("Write property", false, () => _addin.WriteProperty(_value.Text));
            Grid.SetColumn(write, 2);
            row.Children.Add(read);
            row.Children.Add(write);
            top.Children.Add(row);

            var block = new CheckBox { Content = "Block save (tests the before save event)", Margin = new Thickness(0, 8, 0, 8) };
            block.Checked += (s, e) => { _addin.BlockSave = true; Log.Write("Block save on"); };
            block.Unchecked += (s, e) => { _addin.BlockSave = false; Log.Write("Block save off"); };
            top.Children.Add(block);

            top.Children.Add(MakeButton("Open log folder", false, () => Process.Start("explorer.exe", Log.Folder)));
            top.Children.Add(new TextBlock { Text = "Log", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });

            _log.FontFamily = new FontFamily("Consolas");
            _log.FontSize = 11;
            _log.BorderBrush = Brushes.LightGray;

            root.Children.Add(top);
            root.Children.Add(_log);
            Content = root;

            Log.Line += OnLogLine;
            Unloaded += (s, e) => Log.Line -= OnLogLine;
            Loaded += (s, e) => HookKeyboard();
            Log.Write("Task pane control loaded");
        }

        // The task pane treats its child like a dialog and eats keys before WPF sees them.
        // Answering WM_GETDLGCODE with "want all keys and chars" lets text boxes get typing.
        private const int WM_GETDLGCODE = 0x0087;
        private const int DLGC_WANTARROWS = 0x0001;
        private const int DLGC_WANTTAB = 0x0002;
        private const int DLGC_WANTALLKEYS = 0x0004;
        private const int DLGC_WANTCHARS = 0x0080;
        private System.Windows.Interop.HwndSource _source;

        private void HookKeyboard()
        {
            if (_source != null) return;
            _source = PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            if (_source == null) { Log.Write("Keyboard fix: no HwndSource"); return; }
            _source.AddHook(KeyboardHook);
            Log.Write("Keyboard fix hooked on window " + _source.Handle);
        }

        private static IntPtr KeyboardHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_GETDLGCODE) return IntPtr.Zero;
            handled = true;
            return new IntPtr(DLGC_WANTARROWS | DLGC_WANTTAB | DLGC_WANTALLKEYS | DLGC_WANTCHARS);
        }

        private void OnLogLine(string line)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnLogLine(line)));
                return;
            }
            _log.Items.Add(line);
            if (_log.Items.Count > 500) _log.Items.RemoveAt(0);
            _log.ScrollIntoView(line);
        }

        private static Button MakeButton(string text, bool primary, Action click)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            if (primary)
            {
                b.Background = Accent;
                b.Foreground = Brushes.White;
                b.BorderBrush = Accent;
            }
            b.Click += (s, e) =>
            {
                try { click(); } catch (Exception ex) { Log.Error(text, ex); }
            };
            return b;
        }
    }
}

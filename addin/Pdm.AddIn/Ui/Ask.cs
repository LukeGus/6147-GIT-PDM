using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Frc6147.Pdm.AddIn.Ui
{
    // A small window over SOLIDWORKS for questions asked while someone works in a model (not in the pane).
    // Plain: title, text, buttons on the right, cancel first, action last. Esc cancels.
    internal static class Ask
    {
        public static IntPtr Owner { get; set; }
        public static ResourceDictionary Styles { get; set; }

        // Returns true when the action button was clicked.
        public static bool Show(string title, string text, string action, string cancel = "Not now", bool danger = false)
        {
            var w = new Window
            {
                Title = "6147 PDM",
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                MaxWidth = 440,
            };
            if (Styles != null) w.Resources.MergedDictionaries.Add(Styles);
            w.SetResourceReference(Control.BackgroundProperty, "Surface");
            new WindowInteropHelper(w).Owner = Owner;

            var panel = new StackPanel { Margin = new Thickness(24) };
            var t = new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 8) };
            t.SetResourceReference(FrameworkElement.StyleProperty, "TextTitle");
            var body = new TextBlock { Text = text };
            body.SetResourceReference(FrameworkElement.StyleProperty, "TextBody");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
            var no = new Button { Content = cancel, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            no.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
            var yes = new Button { Content = action, IsDefault = true };
            yes.SetResourceReference(FrameworkElement.StyleProperty, danger ? "BtnDanger" : "BtnPrimary");
            var result = false;
            yes.Click += (s, e) => { result = true; w.Close(); };
            no.Click += (s, e) => w.Close();
            if (cancel != null) buttons.Children.Add(no);
            else yes.IsCancel = true;
            buttons.Children.Add(yes);
            panel.Children.Add(t);
            panel.Children.Add(body);
            panel.Children.Add(buttons);
            w.Content = panel;
            w.FontFamily = new FontFamily("Segoe UI");
            w.FontSize = 12;
            w.Loaded += (s, e) => yes.Focus();
            w.ShowDialog();
            return result;
        }

        public static void Tell(string title, string text) => Show(title, text, "Got it", null);
    }
}

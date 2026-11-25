using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    // The tokens from docs/UI.md (portal/web/src/styles/tokens.css), as WPF brushes. Same names, same values.
    internal static class Theme
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            ["Bg"] = "#1A1917", ["Surface"] = "#22211E", ["Raised"] = "#2B2A26", ["Border"] = "#3A3934", ["BorderStrong"] = "#76746C",
            ["Text"] = "#EEEDE8", ["Muted"] = "#A3A19A", ["Accent"] = "#FFD105", ["OnAccent"] = "#212122", ["AccentHover"] = "#E8BD00",
            ["Link"] = "#FFD105", ["Focus"] = "#FFD105", ["Danger"] = "#F2716B", ["Success"] = "#5CC97B", ["Warning"] = "#F59E4C", ["Info"] = "#6AA8F0",
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            ["Bg"] = "#F7F6F2", ["Surface"] = "#FFFFFF", ["Raised"] = "#F0EEE8", ["Border"] = "#DEDBD2", ["BorderStrong"] = "#8E8B82",
            ["Text"] = "#212122", ["Muted"] = "#62605A", ["Accent"] = "#FFD105", ["OnAccent"] = "#212122", ["AccentHover"] = "#E8BD00",
            ["Link"] = "#8A6500", ["Focus"] = "#A57A00", ["Danger"] = "#C2261F", ["Success"] = "#1E7A3A", ["Warning"] = "#B05A00", ["Info"] = "#1F5FB8",
        };

        public static bool IsDark { get; private set; } = true;

        public static ResourceDictionary LoadStyles()
        {
            using (var s = typeof(Theme).Assembly.GetManifestResourceStream("Theme.xaml"))
                return (ResourceDictionary)XamlReader.Load(s);
        }

        public static FrameworkElement LoadPane()
        {
            using (var s = typeof(Theme).Assembly.GetManifestResourceStream("Pane.xaml"))
                return (FrameworkElement)XamlReader.Load(s);
        }

        // SOLIDWORKS themes: 0 light, 1 medium, 2 dark, 3 medium light. Medium and dark get our dark tokens.
        public static bool DarkFor(int swTheme) => swTheme == 1 || swTheme == 2;

        public static void Apply(ResourceDictionary target, bool dark)
        {
            IsDark = dark;
            AddBrushes(target, dark);
        }

        internal static void AddBrushes(ResourceDictionary target, bool dark)
        {
            foreach (var kv in dark ? Dark : Light)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv.Value));
                b.Freeze();
                target[kv.Key] = b;
            }
        }

        public static Brush Brush(string token) => (Brush)Application.Current?.TryFindResource(token) ?? Lookup(token);

        private static ResourceDictionary _current;
        public static void Track(ResourceDictionary d) => _current = d;
        private static Brush Lookup(string token) => _current?[token] as Brush ?? Brushes.Gray;

        // A Lucide icon: 24 unit box drawn at 16 px, stroke 1.75, round ends.
        public static FrameworkElement Icon(string name, string brushToken, double size = 16)
        {
            var path = new Path
            {
                Data = Geometry.Parse(IconData.Paths[name]),
                StrokeThickness = 1.75,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
            path.SetResourceReference(Shape.StrokeProperty, brushToken);
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, SnapsToDevicePixels = true };
        }

        // Icon, color and words for each status. Same as the portal (docs/UI.md section 4), plus add-in only rows.
        public static (string Icon, string Token) ForStatus(StatusKind k)
        {
            switch (k)
            {
                case StatusKind.CheckedOutByMe: return ("pencil", "Link");
                case StatusKind.CheckedOutByOther: return ("lock", "Danger");
                case StatusKind.OutOfDate: return ("cloud-download", "Warning");
                case StatusKind.Modified: return ("file-pen", "Info");
                case StatusKind.New: return ("file-plus", "Info");
                case StatusKind.WaitingToCheckIn: return ("clock", "Info");
                case StatusKind.Released: return ("badge-check", "Success");
                case StatusKind.Revising: return ("rotate-ccw", "Warning");
                case StatusKind.DeletedOnServer: return ("trash-2", "Muted");
                case StatusKind.NotDownloaded: return ("cloud", "Muted");
                default: return ("circle-dashed", "Muted");
            }
        }
    }
}

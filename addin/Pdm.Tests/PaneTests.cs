using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace Frc6147.Pdm.Tests
{
    // The pane's XAML and icons load at runtime inside SOLIDWORKS, so check them here first.
    public class PaneTests
    {
        private static string AddIn(params string[] parts) => Path.Combine(new[] { Repo.Root, "addin", "Pdm.AddIn" }.Concat(parts).ToArray());

        private static void OnSta(Action a)
        {
            Exception error = null;
            var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (error != null) throw new Exception(error.Message, error);
        }

        [Fact]
        public void ThemeAndPaneLoadWithEveryNamedPart() => OnSta(() =>
        {
            var theme = (ResourceDictionary)XamlReader.Parse(File.ReadAllText(AddIn("Ui", "Theme.xaml")));
            foreach (var key in new[] { "TextTitle", "TextBody", "TextMuted", "TextLabel", "TextPartNumber", "BtnPrimary", "BtnSecondary", "BtnGhost", "BtnDanger", "BtnLink", "NodeTemplate" })
                Assert.True(theme.Contains(key), "Theme.xaml has no " + key);
            var pane = (FrameworkElement)XamlReader.Parse(File.ReadAllText(AddIn("Ui", "Pane.xaml")));
            pane.Resources.MergedDictionaries.Add(theme);
            var code = File.ReadAllText(AddIn("Ui", "PdmPane.cs"));
            var names = Regex.Matches(code, @"Find<[^>]+>\(""([A-Za-z]+)""\)").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.True(names.Count > 30);
            foreach (var n in names) Assert.True(pane.FindName(n) != null, "Pane.xaml has no element named " + n);
        });

        [Fact]
        public void EveryIconParsesInsideItsBox() => OnSta(() =>
        {
            var text = File.ReadAllText(AddIn("Icons", "Icons.g.cs"));
            var icons = Regex.Matches(text, @"\[""([a-z0-9-]+)""\] = ""([^""]+)""").Cast<Match>().ToList();
            Assert.True(icons.Count >= 25);
            foreach (var m in icons)
            {
                var g = Geometry.Parse(m.Groups[2].Value);
                var b = g.Bounds;
                Assert.True(b.Left >= -0.5 && b.Top >= -0.5 && b.Right <= 24.5 && b.Bottom <= 24.5, m.Groups[1].Value + " is outside the 24 box: " + b);
            }
            // The status icons from docs/UI.md section 4 are all there.
            foreach (var need in new[] { "pencil", "lock", "cloud-download", "file-pen", "circle-dashed", "badge-check", "rotate-ccw", "trash-2", "check" })
                Assert.Contains(icons, m => m.Groups[1].Value == need);
        });

        [Fact]
        public void UiTextHasNoDashesOrBannedWords()
        {
            var files = Directory.GetFiles(AddIn(), "*.*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains("\\obj\\") && !f.Contains("\\bin\\") && !f.EndsWith("Icons.g.cs"));
            foreach (var f in files)
            {
                var text = File.ReadAllText(f);
                Assert.DoesNotContain("\u2014", text);
                Assert.DoesNotContain("\u2013", text);
                foreach (Match s in Regex.Matches(text, "(?:Text|Content|ToolTip|Title|Show|Tell|Line)[^\"\\n]{0,40}\"([^\"]{3,})\""))
                {
                    var words = s.Groups[1].Value.ToLowerInvariant();
                    foreach (var banned in new[] { " commit", " push", " repo", " lfs", " merge", "submit" })
                        Assert.False(words.Contains(banned), Path.GetFileName(f) + " shows a word students should not see: " + s.Groups[1].Value);
                }
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
            var code = string.Join(Environment.NewLine, Directory.GetFiles(AddIn("Ui"), "*.cs").Select(File.ReadAllText));
            var names = Regex.Matches(code, @"Find<[^>]+>\(""([A-Za-z]+)""\)").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.True(names.Count > 30);
            foreach (var n in names) Assert.True(pane.FindName(n) != null, "Pane.xaml has no element named " + n);
        });

        [Fact]
        public void ShortPaneScrollsToFilesAndCheckInButton() => OnSta(() =>
        {
            var pane = (FrameworkElement)XamlReader.Parse(File.ReadAllText(AddIn("Ui", "Pane.xaml")));
            pane.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(File.ReadAllText(AddIn("Ui", "Theme.xaml"))));
            ((FrameworkElement)pane.FindName("MainView")).Visibility = Visibility.Visible;
            var tree = (TreeView)pane.FindName("Tree");
            var season = new TreeViewItem { Header = "2027", IsExpanded = true };
            var subsystem = new TreeViewItem { Header = "Robot", IsExpanded = true };
            tree.Items.Add(season);
            season.Items.Add(subsystem);
            for (var i = 0; i < 40; i++) subsystem.Items.Add(new TreeViewItem { Header = "File " + i });

            void Layout()
            {
                pane.Measure(new Size(230, 300));
                pane.Arrange(new Rect(0, 0, 230, 300));
                pane.UpdateLayout();
            }

            Layout();
            var treeScroll = (ScrollViewer)tree.Template.FindName("VaultScroll", tree);
            Assert.Equal(Visibility.Visible, treeScroll.ComputedVerticalScrollBarVisibility);
            Assert.True(treeScroll.ScrollableHeight > 0);
            treeScroll.ScrollToBottom();
            Layout();
            var last = (TreeViewItem)subsystem.Items[subsystem.Items.Count - 1];
            Assert.InRange(last.TranslatePoint(new Point(0, last.ActualHeight), treeScroll).Y, 1, treeScroll.ActualHeight + 1);

            var form = (Border)pane.FindName("CheckInView");
            form.Visibility = Visibility.Visible;
            var files = (StackPanel)pane.FindName("CheckInFiles");
            for (var i = 0; i < 25; i++) files.Children.Add(new CheckBox { Content = "CAD part " + i });
            Layout();
            var formScroll = (ScrollViewer)form.Child;
            Assert.True(formScroll.ScrollableHeight > 0);
            formScroll.ScrollToBottom();
            Layout();
            var submit = (Button)pane.FindName("CheckInGo");
            Assert.True(submit.TranslatePoint(new Point(0, submit.ActualHeight), formScroll).Y <= formScroll.ActualHeight);
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FileListsKeepTheirBackgroundWhenPaneIsDisabled(bool searchResults) => OnSta(() =>
        {
            var surface = Color.FromRgb(34, 33, 30);
            var viewport = new Grid { Background = new SolidColorBrush(surface) };
            viewport.Resources["Surface"] = viewport.Background;
            viewport.Resources.MergedDictionaries.Add(
                (ResourceDictionary)XamlReader.Parse(File.ReadAllText(AddIn("Ui", "Theme.xaml"))));
            ItemsControl list = searchResults ? (ItemsControl)new ListBox() : new TreeView();
            viewport.Children.Add(list);
            viewport.IsEnabled = false;
            viewport.Measure(new Size(100, 100));
            viewport.Arrange(new Rect(0, 0, 100, 100));
            viewport.UpdateLayout();

            Assert.False(list.IsEnabled);
            var image = new RenderTargetBitmap(100, 100, 96, 96, PixelFormats.Pbgra32);
            image.Render(viewport);
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect(50, 50, 1, 1), pixel, 4, 0);
            Assert.Equal(surface, Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]));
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

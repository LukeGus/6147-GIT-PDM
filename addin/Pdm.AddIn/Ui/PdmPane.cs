using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    // The 6147 task pane. Layout in Pane.xaml, looks in Theme.xaml, state in PdmApp.
    internal sealed partial class PdmPane
    {
        public FrameworkElement View { get; }
        private readonly PdmApp _app;
        private readonly ResourceDictionary _brushes = new ResourceDictionary();
        private readonly ResourceDictionary _styles;
        private readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _selected;
        private VaultStatus _shownStatus;
        private List<Node> _nodes = new List<Node>();
        private List<string> _shownChoices;
        private Action _confirmAction;

        private T Find<T>(string name) where T : class => (T)View.FindName(name) ?? throw new InvalidOperationException("Pane part missing: " + name);

        private readonly FrameworkElement _signInView, _setupView, _mainView, _folderPicker, _setupProgress, _progressPanel, _messagePanel,
            _checkInView, _confirmView, _detailsPanel, _treeEmpty, _setupNote, _setupError, _signInError, _checkInError;
        private readonly Button _signIn, _setupBtn, _setupCancel, _messageClose, _messageAction, _checkInCancel, _checkInGo,
            _confirmCancel, _confirmGo, _signOut, _folders;
        private readonly TextBlock _setupPath, _setupProgressText, _progressText, _messageText, _statusText, _treeEmptyTitle, _treeEmptyText,
            _confirmTitle, _confirmText, _setupTitle, _setupIntro;
        private readonly ProgressBar _progressBar, _setupProgressBar;
        private readonly StackPanel _folderList, _checkInFiles, _details;
        private readonly WrapPanel _toolbar;
        private readonly TreeView _tree;
        private readonly ContentControl _messageIcon;
        private readonly TextBox _comment;
        private readonly CheckBox _keep, _confirmChoice;
        private readonly System.Windows.Shapes.Ellipse _dot;
        private Button _getLatest, _checkOut, _checkInBtn, _undo, _refresh;

        public PdmPane(PdmApp app, bool dark)
        {
            _app = app;
            View = Theme.LoadPane();
            _styles = Theme.LoadStyles();
            Theme.Apply(_brushes, dark);
            Theme.Track(_brushes);
            View.Resources.MergedDictionaries.Add(_brushes);
            View.Resources.MergedDictionaries.Add(_styles);
            var forDialogs = new ResourceDictionary();
            forDialogs.MergedDictionaries.Add(_brushes);
            forDialogs.MergedDictionaries.Add(_styles);
            Ask.Styles = forDialogs;

            _signInView = Find<FrameworkElement>("SignInView");
            _setupView = Find<FrameworkElement>("SetupView");
            _mainView = Find<FrameworkElement>("MainView");
            _folderPicker = Find<FrameworkElement>("FolderPicker");
            _setupProgress = Find<FrameworkElement>("SetupProgress");
            _progressPanel = Find<FrameworkElement>("ProgressPanel");
            _messagePanel = Find<FrameworkElement>("MessagePanel");
            _checkInView = Find<FrameworkElement>("CheckInView");
            _confirmView = Find<FrameworkElement>("ConfirmView");
            _detailsPanel = Find<FrameworkElement>("DetailsPanel");
            _treeEmpty = Find<FrameworkElement>("TreeEmpty");
            _setupNote = Find<FrameworkElement>("SetupNote");
            _setupError = Find<FrameworkElement>("SetupError");
            _signInError = Find<FrameworkElement>("SignInError");
            _checkInError = Find<FrameworkElement>("CheckInError");
            _signIn = Find<Button>("SignInButton");
            _setupBtn = Find<Button>("SetupButton");
            _setupCancel = Find<Button>("SetupCancel");
            _messageClose = Find<Button>("MessageClose");
            _messageAction = Find<Button>("MessageAction");
            _checkInCancel = Find<Button>("CheckInCancel");
            _checkInGo = Find<Button>("CheckInGo");
            _confirmCancel = Find<Button>("ConfirmCancel");
            _confirmGo = Find<Button>("ConfirmGo");
            _signOut = Find<Button>("SignOutLink");
            _folders = Find<Button>("FoldersLink");
            _setupPath = Find<TextBlock>("SetupPath");
            _setupTitle = Find<TextBlock>("SetupTitle");
            _setupIntro = Find<TextBlock>("SetupIntro");
            _setupProgressText = Find<TextBlock>("SetupProgressText");
            _progressText = Find<TextBlock>("ProgressText");
            _messageText = Find<TextBlock>("MessageText");
            _statusText = Find<TextBlock>("StatusText");
            _treeEmptyTitle = Find<TextBlock>("TreeEmptyTitle");
            _treeEmptyText = Find<TextBlock>("TreeEmptyText");
            _confirmTitle = Find<TextBlock>("ConfirmTitle");
            _confirmText = Find<TextBlock>("ConfirmText");
            _progressBar = Find<ProgressBar>("ProgressBar");
            _setupProgressBar = Find<ProgressBar>("SetupProgressBar");
            _folderList = Find<StackPanel>("FolderList");
            _checkInFiles = Find<StackPanel>("CheckInFiles");
            _details = Find<StackPanel>("Details");
            _toolbar = Find<WrapPanel>("Toolbar");
            _tree = Find<TreeView>("Tree");
            _messageIcon = Find<ContentControl>("MessageIcon");
            _comment = Find<TextBox>("CheckInComment");
            _keep = Find<CheckBox>("KeepCheckedOut");
            _confirmChoice = Find<CheckBox>("ConfirmChoice");
            _dot = Find<System.Windows.Shapes.Ellipse>("StatusDot");

            _tree.ItemTemplate = (DataTemplate)_styles["NodeTemplate"];
            _messageClose.Content = Theme.Icon("x", "Muted", 14);
            AutomationProperties.SetName(_messageClose, "Close");
            BuildToolbar();
            Wire();
            _app.Changed += Render;
            Render();
        }

        public void SetTheme(bool dark)
        {
            if (dark == Theme.IsDark && _brushes.Count > 0) return;
            Theme.Apply(_brushes, dark);
            _shownStatus = null;
            Render();
        }

        // ---------------- Toolbar and wiring ----------------

        private Button ToolButton(string icon, string label, string tip, Action click)
        {
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var ic = Theme.Icon(icon, "Text");
            ic.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(ic);
            content.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 });
            var b = new Button { Content = content, ToolTip = tip, MinWidth = 44, Margin = new Thickness(0), Padding = new Thickness(6, 6, 6, 4) };
            b.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
            AutomationProperties.SetName(b, label);
            b.Click += (s, e) => Safe(click);
            _toolbar.Children.Add(b);
            return b;
        }

        private void BuildToolbar()
        {
            ToolButton("file-plus", "New file", "Make a part, assembly, or drawing", () => _ = RunPaneAction(NewFile));
            ToolButton("folder-open", "Library", "Insert a library component", () =>
            {
                var vault = _app.Vault;
                if (vault != null) _ = Library(LibraryRoot(vault));
            });
            ToolButton("clock", "History", "Versions and deleted files", () => _ = RunPaneAction(() => History(SelectedNode)));
            _getLatest = ToolButton("download", "Get latest", "Get the newest version of every file from the server", () => _ = _app.GetLatestAsync());
            _checkOut = ToolButton("pencil", "Check out", "Check out the selected file so you can change it", CheckOutSelected);
            _checkInBtn = ToolButton("upload", "Check in", "Send your changes to the server", OpenCheckIn);
            _undo = ToolButton("undo-2", "Undo", "Undo check out: go back to the last checked in version", UndoSelected);
            _refresh = ToolButton("refresh-cw", "Refresh", "Check the server for changes", () => _ = _app.RefreshAsync(true));
        }

        private int _libraryRequest;

        private async System.Threading.Tasks.Task RunPaneAction(Func<System.Threading.Tasks.Task> action)
        {
            if (_app.Busy || !View.IsEnabled) return;
            View.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
            finally { View.IsEnabled = true; }
        }

        private static string LibraryRoot(Vault vault) =>
            System.IO.Directory.Exists(vault.Full(vault.Settings.LibraryDir)) ? vault.Settings.LibraryDir : "Library";

        internal async System.Threading.Tasks.Task Library(string folder)
        {
            var vault = _app.Vault;
            if (_app.Busy || vault == null) return;
            var request = ++_libraryRequest;
            var rows = Find<StackPanel>("ReferenceRows");
            rows.Children.Clear();
            var panel = Find<DockPanel>("ReferencesPanel");
            panel.Visibility = Visibility.Visible;
            Find<TextBlock>("ReferencesTitle").Text = folder;
            try
            {
                var tree = await vault.Portal.TreeAsync(folder, System.Threading.CancellationToken.None);
                if (request != _libraryRequest || vault != _app.Vault) return;
                void FolderButton(string name, string path)
                {
                    var button = new Button { Content = name };
                    button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");
                    button.Click += (s, e) => _ = Library(path);
                    rows.Children.Add(button);
                }
                if (folder != LibraryRoot(vault) && folder != "Library") FolderButton("Up one folder", VaultPaths.Folder(folder));
                foreach (var child in tree.Folders) FolderButton(child.Name, child.Path);
                var files = tree.Files.Where(f => f.File.Kind == "part" || f.File.Kind == "assembly").ToList();
                if (files.Count == 0 && tree.Folders.Count == 0) rows.Children.Add(new TextBlock { Text = "No components in this folder." });
                foreach (var item in files)
                {
                    var path = item.File.Path;
                    var full = vault.Full(path);
                    if (vault.ToVault(full) != path || VaultPaths.Folder(path) != folder) throw new PdmException("Invalid library path.");
                    var content = new StackPanel { Orientation = Orientation.Horizontal };
                    var picture = new Image { Width = 48, Height = 40, Margin = new Thickness(0, 0, 8, 0) };
                    content.Children.Add(picture);
                    content.Children.Add(new TextBlock { Text = item.File.Name, VerticalAlignment = VerticalAlignment.Center });
                    var button = new Button { Content = content, ToolTip = "Click to insert or drag into an assembly" };
                    button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");
                    async System.Threading.Tasks.Task<bool> Ready()
                    {
                        if (vault != _app.Vault || _app.Busy) return false;
                        if (!System.IO.File.Exists(full) || VaultPaths.IsLfsPointer(full)) await _app.DownloadAsync(new[] { path });
                        return vault == _app.Vault && System.IO.File.Exists(full) && !VaultPaths.IsLfsPointer(full);
                    }
                    button.Click += async (s, e) =>
                    {
                        try { if (await Ready()) _app.Host.InsertComponent(full); }
                        catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
                    };
                    Point? start = null;
                    button.PreviewMouseLeftButtonDown += (s, e) => start = e.GetPosition(button);
                    button.PreviewMouseMove += async (s, e) =>
                    {
                        if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
                        var delta = e.GetPosition(button) - start.Value;
                        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                        start = null;
                        try
                        {
                            _app.Host.InsertTarget();
                            if (await Ready() && Mouse.LeftButton == MouseButtonState.Pressed)
                                DragDrop.DoDragDrop(button, new DataObject(DataFormats.FileDrop, new[] { full }), DragDropEffects.Copy);
                        }
                        catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
                    };
                    rows.Children.Add(button);
                    var detail = await vault.Portal.FileByPathAsync(path, System.Threading.CancellationToken.None);
                    var png = await vault.Portal.PreviewAsync(detail?.Latest?.LfsOid, System.Threading.CancellationToken.None);
                    if (request != _libraryRequest || vault != _app.Vault) return;
                    if (png != null)
                    using (var stream = new System.IO.MemoryStream(png))
                    {
                        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                        picture.Source = bitmap;
                    }
                }
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        internal async System.Threading.Tasks.Task NewFile()
        {
            if (_app.Busy || _app.Vault == null) return;
            try
            {
                var vault = _app.Vault;
                var rules = VaultRules.Load(vault.Root);
                var form = new InputForm("New file");
                var type = form.Choice("File type", new[] { "Part", "Assembly", "Drawing" });
                var subs = form.Choice("Subsystem", rules.Subsystems.Select(s => s.Name));
                var description = form.Text("Description");
                if (!form.Show("Continue")) return;
                var kind = ((string)type.SelectedItem).ToLowerInvariant();
                var sub = rules.Subsystems[subs.SelectedIndex];
                var name = description.Text.Trim();
                if (name.Length == 0 || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                    throw new PdmException("Enter a description that can be used in a file name.");
                string model = null, number = null;
                if (kind == "drawing")
                {
                    var pick = new Microsoft.Win32.OpenFileDialog { Title = "Choose the model for this drawing",
                        InitialDirectory = vault.Full(sub.Folder), Filter = "Models|*.sldprt;*.sldasm" };
                    if (pick.ShowDialog() != true) return;
                    model = pick.FileName;
                    var path = vault.ToVault(model);
                    if (path == null || (number = rules.NumberFromName(VaultPaths.FileName(path))) == null)
                        throw new PdmException("Choose a numbered model in the vault.");
                    sub = rules.SubsystemFor(path) ?? sub;
                    if (VaultPaths.IsLfsPointer(model)) await _app.DownloadAsync(new[] { path });
                    if (VaultPaths.IsLfsPointer(model)) throw new PdmException("Download the model before making the drawing.");
                }
                var templateExt = kind == "part" ? "prtdot" : kind == "drawing" ? "drwdot" : "asmdot";
                var templatePath = await vault.ApprovedTemplateAsync(templateExt, System.Threading.CancellationToken.None);
                if (templatePath == null)
                {
                    var template = new Microsoft.Win32.OpenFileDialog { Title = "Choose a " + kind + " template", Filter = "SOLIDWORKS templates|*." + templateExt };
                    var preferred = _app.Host.DefaultTemplate(kind);
                    if (System.IO.File.Exists(preferred))
                    {
                        template.InitialDirectory = System.IO.Path.GetDirectoryName(preferred);
                        template.FileName = preferred;
                    }
                    if (template.ShowDialog() != true) return;
                    templatePath = template.FileName;
                }
                if (number == null) number = await vault.Portal.ReserveNumberAsync(sub.Code, kind, name, System.Threading.CancellationToken.None);
                var destination = DesignRules.NamedFile(sub.Folder, number, name, kind);
                if (!Ask.Show("Create this file?", destination, "Create file", "Cancel")) return;
                _app.Host.NewDocument(templatePath, vault.Full(destination), model);
                _app.Host.WriteProperties(vault.Full(destination), new Dictionary<string, string>
                {
                    ["Number"] = number, ["Description"] = name, ["Designer"] = _app.Me,
                    ["Subsystem"] = sub.Code, ["State"] = "Work in progress"
                });
                var info = _app.Host.Describe(vault.Full(destination));
                if (info != null) _app.Host.EditCard(vault.Full(destination), destination, rules, info, _app.Me);
                _app.SoonRefreshLocal();
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        private static void Safe(Action a)
        {
            try { a(); } catch (Exception ex) { Log.Error("Pane", ex); }
        }

        private void Wire()
        {
            Find<Button>("ReferencesBack").Click += (sender, args) =>
                Find<DockPanel>("ReferencesPanel").Visibility = Visibility.Collapsed;
            _signIn.Click += (s, e) => Safe(() => _ = _app.SignInAsync());
            _setupBtn.Click += (s, e) => Safe(() =>
            {
                if (_app.FolderChoices.Count == 0) _ = _app.SetupCloneAsync();
                else _ = _app.DownloadFoldersAsync(PickedInList());
            });
            _setupCancel.Click += (s, e) => Safe(_app.CancelFolderPicker);
            _messageClose.Click += (s, e) => Safe(_app.CloseMessage);
            _messageAction.Click += (s, e) => Safe(() => { var a = _app.Message?.Action; _app.CloseMessage(); a?.Invoke(); });
            _signOut.Click += (s, e) => Safe(() =>
            {
                if (Ask.Show("Sign out?", "You stay set up on this PC. Sign in again to check files in and out.", "Sign out", "Cancel")) _app.SignOut();
            });
            _folders.Click += (s, e) => Safe(() => _ = _app.ShowFolderPickerAsync());
            _checkInCancel.Click += (s, e) => Safe(() => _checkInView.Visibility = Visibility.Collapsed);
            _checkInGo.Click += (s, e) => Safe(() => _ = DoCheckIn());
            _confirmCancel.Click += (s, e) => Safe(() => { _confirmView.Visibility = Visibility.Collapsed; _confirmAction = null; });
            _confirmGo.Click += (s, e) => Safe(() => { _confirmView.Visibility = Visibility.Collapsed; var a = _confirmAction; _confirmAction = null; a?.Invoke(); });

            _tree.SelectedItemChanged += (s, e) => Safe(() =>
            {
                _selected = (e.NewValue as Node)?.Path;
                RenderToolbar();
                RenderDetails();
            });
            _tree.MouseDoubleClick += (s, e) => Safe(() =>
            {
                var n = NodeFromSource(e.OriginalSource as DependencyObject);
                if (n == null || n.IsFolder) return;
                e.Handled = true;
                OpenNode(n);
            });
            _tree.PreviewMouseRightButtonDown += (s, e) => Safe(() =>
            {
                var item = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject);
                if (item != null) { item.IsSelected = true; item.Focus(); }
            });
            _tree.ContextMenuOpening += (s, e) => Safe(() =>
            {
                var n = SelectedNode;
                if (n == null) { e.Handled = true; return; }
                _tree.ContextMenu = BuildMenu(n);
            });
            _tree.KeyDown += (s, e) => Safe(() =>
            {
                if (e.Key == Key.Enter && SelectedNode is Node n && !n.IsFolder) { OpenNode(n); e.Handled = true; }
            });
        }

        private static T Ancestor<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T)) d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        private static Node NodeFromSource(DependencyObject d) => Ancestor<TreeViewItem>(d)?.DataContext as Node;

        private Node SelectedNode => _tree.SelectedItem as Node;

        private void OpenNode(Node n)
        {
            if (n.Status?.NotDownloaded == true) { _ = _app.DownloadAsync(new[] { n.Path }); return; }
            _app.OpenFile(n.Path);
        }

        // ---------------- Actions from the pane ----------------

        private void CheckOutSelected()
        {
            var n = SelectedNode;
            if (n != null && !n.IsFolder) CheckOutPath(n.Path);
        }

        // An assembly or drawing asks whether to check out the files inside it too.
        private void CheckOutPath(string path)
        {
            var name = VaultPaths.FileName(path);
            if (VaultPaths.Kind(path) == "assembly" || VaultPaths.Kind(path) == "drawing")
            {
                var kids = _app.ChildrenInVault(path).Where(p =>
                {
                    var s = _app.Status?.Get(p);
                    return s != null && s.Tracked && s.Lock == null;
                }).ToList();
                if (kids.Count > 0)
                {
                    Confirm("Check out " + name,
                        name + " uses " + Vault.Plural(kids.Count, "file") + " from the vault that nobody has checked out.",
                        "Also check out the files inside it (" + kids.Count + ")", "Check out",
                        alsoKids => _ = _app.CheckOutAsync(new[] { path }.Concat(alsoKids ? kids : new List<string>()).ToList()));
                    return;
                }
            }
            _ = _app.CheckOutAsync(new[] { path });
        }

        private void UndoSelected()
        {
            var n = SelectedNode;
            if (n != null && !n.IsFolder) UndoFor(n.Path);
        }

        public void UndoFor(string path)
        {
            var s = _app.Status?.Get(path);
            if (s?.Modified != true) { _ = _app.UndoAsync(new[] { path }); return; }
            Confirm("Undo check out of " + s.Name + "?",
                "Your changes since you checked it out are lost. The file goes back to the last checked in version.", null,
                "Undo check out", ignored => { _ = _app.UndoAsync(new[] { path }); }, danger: true);
        }

        public void CheckOutFor(string path) => CheckOutPath(path);

        public void OpenCheckInFor(string path)
        {
            _selected = path;
            OpenCheckIn();
        }

        private void Confirm(string title, string text, string choice, string go, Action<bool> action, bool danger = false)
        {
            _confirmTitle.Text = title;
            _confirmText.Text = text;
            _confirmChoice.Visibility = choice == null ? Visibility.Collapsed : Visibility.Visible;
            _confirmChoice.Content = choice;
            _confirmChoice.IsChecked = true;
            _confirmGo.Content = go;
            _confirmGo.SetResourceReference(FrameworkElement.StyleProperty, danger ? "BtnDanger" : "BtnPrimary");
            _confirmAction = () => action(_confirmChoice.IsChecked == true);
            _checkInView.Visibility = Visibility.Collapsed;
            _confirmView.Visibility = Visibility.Visible;
            _confirmGo.Focus();
        }

        private void OpenCheckIn()
        {
            var files = _app.CheckInCandidates();
            if (files.Count == 0) { _app.Show(MessageKind.Info, "Nothing to check in. Check out a file and change it first."); return; }
            var preselect = files.Any(f => f.Path.Equals(_selected, StringComparison.OrdinalIgnoreCase))
                ? new HashSet<string>(new[] { _selected }, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            _checkInFiles.Children.Clear();
            foreach (var f in files)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var (icon, token) = Theme.ForStatus(f.Kind);
                var ic = Theme.Icon(icon, token);
                ic.Margin = new Thickness(0, 0, 6, 0);
                row.Children.Add(ic);
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = f.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                var folder = new TextBlock { Text = VaultPaths.Folder(f.Path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
                folder.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                text.Children.Add(folder);
                row.Children.Add(text);
                var cb = new CheckBox { Content = row, Tag = f.Path, IsChecked = preselect.Contains(f.Path), Margin = new Thickness(0, 0, 0, 4), ToolTip = f.Words };
                cb.Checked += (s, e) => UpdateCheckInButton();
                cb.Unchecked += (s, e) => UpdateCheckInButton();
                _checkInFiles.Children.Add(cb);
            }
            _checkInError.Visibility = Visibility.Collapsed;
            _keep.IsChecked = false;
            UpdateCheckInButton();
            _confirmView.Visibility = Visibility.Collapsed;
            _checkInView.Visibility = Visibility.Visible;
            _comment.Focus();
        }

        private List<string> CheckedFiles() =>
            _checkInFiles.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();

        private void UpdateCheckInButton()
        {
            var n = CheckedFiles().Count;
            _checkInGo.Content = n == 0 ? "Check in" : "Check in " + Vault.Plural(n, "file");
            _checkInGo.IsEnabled = n > 0 && !_app.Busy;
        }

        private async System.Threading.Tasks.Task DoCheckIn()
        {
            var files = CheckedFiles();
            if (string.IsNullOrWhiteSpace(_comment.Text))
            {
                ShowCheckInError("Write a short comment about what you changed, so the team knows.");
                return;
            }
            _checkInError.Visibility = Visibility.Collapsed;
            _checkInGo.IsEnabled = false;
            var err = await _app.CheckInAsync(new CheckInRequest { Files = files, Comment = _comment.Text.Trim(), KeepCheckedOut = _keep.IsChecked == true });
            if (err == null)
            {
                _checkInView.Visibility = Visibility.Collapsed;
                _comment.Text = "";
            }
            else
            {
                _app.CloseMessage();
                ShowCheckInError(err);
            }
            UpdateCheckInButton();
        }

        private void ShowCheckInError(string text)
        {
            ((TextBlock)_checkInError).Text = text;
            _checkInError.Visibility = Visibility.Visible;
        }

        // Menus ignore a plain Separator style, so each one gets ours by name.
        private Separator Sep()
        {
            var s = new Separator();
            s.SetResourceReference(FrameworkElement.StyleProperty, "MenuSeparator");
            return s;
        }

        private ContextMenu BuildMenu(Node n)
        {
            var m = new ContextMenu();
            void Item(string icon, string text, bool enabled, Action click)
            {
                var mi = new MenuItem { Header = text, Icon = Theme.Icon(icon, "Text"), IsEnabled = enabled && !_app.Busy };
                mi.Click += (s, e) => Safe(click);
                m.Items.Add(mi);
            }
            var s = n.Status;
            if (!n.IsFolder)
            {
                if (s?.NotDownloaded == true) Item("download", "Download", true, () => _ = _app.DownloadAsync(new[] { n.Path }));
                else Item("file", "Open", s?.Exists == true, () => _app.OpenFile(n.Path));
                m.Items.Add(Sep());
                if (VaultPaths.IsCad(n.Path))
                    Item("pencil", "Data card", s?.Exists == true && !s.NotDownloaded, () =>
                    {
                        var path = _app.Vault.Full(n.Path);
                        try
                        {
                            var info = _app.Host.Describe(path) ?? throw new PdmException("Could not open this file.");
                            var rules = VaultRules.Load(_app.Vault.Root);
                            if (s.New || s.LockMine) _app.Host.EditCard(path, n.Path, rules, info, _app.Me);
                            else CardForm.Edit(n.Path, rules, info, _app.Me, true);
                        }
                        catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
                        finally { _app.Host.Finish(); }
                    });
                Item("pencil", "Check out", CanCheckOut(s), CheckOutSelected);
                Item("upload", "Check in", s != null && (s.LockMine || s.New || s.Modified), OpenCheckIn);
                Item("undo-2", "Undo check out", s != null && s.Tracked && (s.LockMine || s.Modified), UndoSelected);
                m.Items.Add(Sep());
            }
            Item("download", "Get latest", true, () => _ = _app.GetLatestAsync());
            Item("folder-open", n.IsFolder ? "Open folder" : "Show in folder", true, () => _app.OpenFolder(n.Path));
            if (n.IsFolder && !string.IsNullOrEmpty(n.Path) && _app.Vault != null)
                Item("trash-2", "Delete folder", true, () => _ = RunPaneAction(() => DeleteFolder(n)));
            if (!n.IsFolder && _app.Vault != null && PortalId(n) is long id && id > 0)
            {
                Item("clock", "History", true, () => _ = RunPaneAction(() => History(n)));
                Item("pencil", "Rename or move", s.Tracked && s.PortalState != "Released", () => _ = RunPaneAction(() => MoveDesign(n, id)));
                if (VaultPaths.Kind(n.Path) == "assembly") Item("file-plus", "Copy design", true, () => _ = RunPaneAction(() => CopyDesign(n)));
                Item("badge-check", "Release", true, () => _ = RunPaneAction(() => Release(n, id)));
                Item("rotate-ccw", "Revise", s.PortalState == "Released", () => _ = RunPaneAction(() => Revise(n, id)));
                Item("trash-2", "Delete file", s.Tracked && !s.Modified && s.PortalState != "Released", () => _ = RunPaneAction(() => Delete(n, id)));
                Item("file", "Where used", true, () => _ = ShowReferences(n, id, false));
                if (VaultPaths.Kind(n.Path) == "assembly")
                    Item("file", "Bill of materials", true, () => _ = ShowReferences(n, id, true));
                Item("external-link", "Show in the portal", true, () => _app.OpenInPortal(id));
            }
            return m;
        }

        internal async System.Threading.Tasks.Task ShowReferences(Node node, long id, bool bom)
        {
            _libraryRequest++;
            var panel = Find<DockPanel>("ReferencesPanel");
            var rows = Find<StackPanel>("ReferenceRows");
            rows.Children.Clear();
            Find<TextBlock>("ReferencesTitle").Text = (bom ? "Bill of materials" : "Where used") + "\n" + VaultPaths.FileName(node.Path);
            panel.Visibility = Visibility.Visible;
            var loading = new TextBlock { Text = "Loading files..." };
            rows.Children.Add(loading);
            try
            {
                var vault = _app.Vault;
                var files = await vault.Portal.ReferencesAsync(id, bom, System.Threading.CancellationToken.None);
                if (!rows.Children.Contains(loading) || _app.Vault != vault) return;
                if (files == null) throw new PdmException("The portal could not find this file.");
                loading.Text = bom ? "This assembly has no indexed parts." : "No indexed file uses this file.";
                if (files.Count > 0) rows.Children.Clear();
                foreach (var row in files)
                {
                    var path = row.Path;
                    var full = vault.Full(path);
                    if (!string.Equals(vault.ToVault(full), path, StringComparison.OrdinalIgnoreCase) || !VaultPaths.IsCad(path))
                        throw new PdmException("The portal returned a file outside the vault.");
                    var caption = VaultPaths.FileName(path);
                    if (!string.IsNullOrEmpty(row.Configuration)) caption += " | " + row.Configuration;
                    if (row.Quantity.HasValue) caption += " | Qty " + row.Quantity;
                    var button = new Button { Content = caption, ToolTip = path, IsEnabled = !row.Missing,
                        Margin = new Thickness(Math.Max(0, row.Level - 1) * 8, 0, 0, 4) };
                    button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");
                    button.Click += async (sender, args) =>
                    {
                        if (_app.Busy || _app.Vault != vault) return;
                        if (VaultPaths.IsLfsPointer(full) || !System.IO.File.Exists(full))
                            await _app.DownloadAsync(new[] { path });
                        if (_app.Vault == vault && System.IO.File.Exists(full) && !VaultPaths.IsLfsPointer(full))
                            _app.OpenFile(path);
                    };
                    rows.Children.Add(button);
                }
            }
            catch (Exception ex)
            {
                rows.Children.Clear();
                rows.Children.Add(new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap });
            }
        }

        private static long? PortalId(Node n) => n.Status?.PortalId;

        internal async System.Threading.Tasks.Task DeleteFolder(Node node)
        {
            var vault = _app.Vault;
            var status = await vault.StatusAsync(true, default);
            var children = status.Files.Values.Where(f => f.Path.StartsWith(node.Path + "/", StringComparison.OrdinalIgnoreCase) &&
                VaultPaths.IsCad(f.Path)).OrderBy(f => f.Path).ToList();
            var paths = children.Where(f => f.Tracked).Select(f => f.Path).ToArray();
            if (paths.Length == 0) throw new PdmException("There are no saved CAD files in this folder.");
            var blocked = children.FirstOrDefault(f => f.New || f.Modified || f.OutOfDate || f.Queued || f.DeletedOnServer ||
                f.PortalState == "Released" || f.PortalState == "Revising" || f.Lock != null && !f.LockMine);
            if (!status.Online || blocked != null)
                throw new PdmException(blocked == null ? "Connect to the server before deleting a folder." :
                    "Check the status of " + blocked.Path + " before deleting this folder. " + blocked.Words);
            var docs = paths.Select(vault.CheckedCadPath).ToList();
            var parents = docs.SelectMany(_app.Host.OpenParents).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(p => _app.Host.Dependencies(p).Count);
            var close = parents.Concat(docs).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (_app.Host.UnsavedAmong(close).Count > 0) throw new PdmException("Check in your open changes before deleting this folder.");
            if (!Ask.Show("Delete " + VaultPaths.FileName(node.Path) + "?", "This removes " + Vault.Plural(paths.Length, "CAD file") +
                ". Files that use them may lose their references. You can restore them from History.", "Delete folder", "Cancel", true)) return;
            var checkout = await vault.CheckOutAsync(paths, null, default);
            if (!checkout.Ok)
            {
                var newLocks = checkout.Done.Where(p => status.Get(p)?.LockMine != true).ToArray();
                if (newLocks.Length > 0) await vault.UndoCheckOutAsync(newLocks, null, default);
                throw new PdmException(string.Join("\n", checkout.Problems.Concat(checkout.OutOfDate)));
            }
            foreach (var doc in close) _app.Host.CloseClean(doc);
            var result = await vault.DeleteAsync(paths, "Delete folder " + node.Path, default);
            if (!result.Ok) throw new PdmException(string.Join("\n", result.Problems));
            _app.Show(MessageKind.Info, result.Queued ? "The deletion is waiting to send." : "Folder CAD files deleted.");
            _app.SoonRefresh(true);
        }

        internal async System.Threading.Tasks.Task Delete(Node node, long id)
        {
            try
            {
                var vault = _app.Vault;
                var full = vault.CheckedCadPath(node.Path);
                var parents = await vault.Portal.ReferencesAsync(id, false, default);
                if (parents == null) throw new PdmException("Could not check which files use this file.");
                var openParents = _app.Host.OpenParents(full).OrderByDescending(p => _app.Host.Dependencies(p).Count).ToList();
                var close = openParents.Concat(new[] { full }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var unsaved = _app.Host.UnsavedAmong(close);
                if (unsaved.Count > 0) throw new PdmException("Save and check in your open changes before deleting this file: " + string.Join(", ", unsaved));
                var uses = parents.Select(p => p.Path).Concat(openParents.Select(p => vault.ToVault(p) ?? p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var warning = uses.Count == 0 ? "You can restore it from History." :
                    "These files use it and will lose their reference:\n" + string.Join("\n", uses);
                if (openParents.Count > 0) warning += "\nOpen parents will close.";
                if (!Ask.Show("Delete " + VaultPaths.FileName(node.Path) + "?", warning, "Delete file", "Cancel", true)) return;
                var lockResult = await vault.CheckOutAsync(new[] { node.Path }, null, default);
                if (!lockResult.Ok) throw new PdmException(string.Join("\n", lockResult.Problems.Concat(lockResult.OutOfDate)));
                foreach (var doc in close) _app.Host.CloseClean(doc);
                var result = await vault.DeleteAsync(node.Path, "Delete " + VaultPaths.FileName(node.Path), default);
                if (!result.Ok) throw new PdmException(string.Join("\n", result.Problems));
                _app.SoonRefresh(true);
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        internal async System.Threading.Tasks.Task History(Node node)
        {
            if (_app.Busy || _app.Vault == null) return;
            try
            {
                var vault = _app.Vault;
                var form = new InputForm("History");
                var choices = node?.Status?.PortalId != null ? new[] { "File versions", "Deleted files" } : new[] { "Deleted files" };
                var section = form.Choice("Show", choices);
                if (!form.Show("Show history")) return;
                var deleted = (string)section.SelectedItem == "Deleted files";
                string commit, path, current;
                bool open = false;
                if (deleted)
                {
                    var files = await vault.Portal.DeletedAsync(default);
                    if (files == null || files.Count == 0) { _app.Show(MessageKind.Info, "No deleted files."); return; }
                    var pick = new InputForm("Deleted files");
                    var row = pick.Choice("File to restore", files.Select(f => f.Path));
                    var scope = pick.Choice("Restore", new[] { "This file", "All CAD files from the same deletion" });
                    if (!pick.Show("Restore")) return;
                    var selected = files[row.SelectedIndex];
                    var paths = scope.SelectedIndex == 0 || string.IsNullOrEmpty(selected.DeletedInCommit) ? new[] { selected.Path } :
                        files.Where(f => f.DeletedInCommit == selected.DeletedInCommit).Select(f => f.Path).ToArray();
                    var result = await vault.RestoreDeletedAsync(paths, selected.RestoreFromCommit,
                        "Restore " + Vault.Plural(paths.Length, "CAD file") + " from " + selected.RestoreFromCommit.Substring(0, 8), default);
                    if (!result.Ok) throw new PdmException(string.Join("\n", result.Problems));
                    _app.Show(MessageKind.Info, result.Queued ? "The restore is waiting to send." : "Restored " + Vault.Plural(paths.Length, "file") + ".");
                    _app.SoonRefresh(true);
                    return;
                }
                else
                {
                    var versions = await vault.Portal.HistoryAsync(node.Status.PortalId.Value, default);
                    var saved = versions?.Where(v => v.LfsOid != null).ToList();
                    if (saved == null || saved.Count == 0) { _app.Show(MessageKind.Info, "No saved versions."); return; }
                    var pick = new InputForm("File versions");
                    var row = pick.Choice("Version", saved.Select(v => v.Date.LocalDateTime + " | " + v.Author + " | " + v.Comment));
                    var action = pick.Choice("Action", new[] { "Open read-only", "Roll back as a new version" });
                    if (!pick.Show("Continue")) return;
                    var selected = saved[row.SelectedIndex];
                    path = selected.Path;
                    current = node.Path;
                    commit = selected.Commit;
                    open = action.SelectedIndex == 0;
                }
                var target = vault.CheckedCadPath(current);
                var copy = await vault.SnapshotAsync(commit, path, default);
                if (open) { _app.Host.OpenHistorical(copy, path, vault.Root); return; }
                if (_app.Host.UnsavedAmong(new[] { target }).Count > 0) throw new PdmException("Check in your open changes first.");
                var checkout = await vault.CheckOutAsync(new[] { current }, null, default);
                if (!checkout.Ok) throw new PdmException(string.Join("\n", checkout.Problems.Concat(checkout.OutOfDate)));
                if ((await vault.StatusAsync(false, default)).Get(current)?.Modified != false)
                    throw new PdmException("Check in the changes to this file first.");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                _app.Host.BeforeFilesChange(new[] { target });
                try
                {
                    System.IO.File.Copy(copy, target, true);
                    new System.IO.FileInfo(target).IsReadOnly = false;
                }
                finally { _app.Host.AfterFilesChange(new[] { target }); }
                await _app.CheckInAsync(new CheckInRequest { Files = new List<string> { current },
                    Comment = "Roll back " + VaultPaths.FileName(current) + " from " + commit.Substring(0, 8) });
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        private static bool CanCheckOut(FileStatus s) =>
            s != null && s.Lockable && s.Tracked && s.Lock == null && !s.Queued && s.Kind != StatusKind.DeletedOnServer;

        // The smallest list of folders that covers what is ticked: a ticked parent stands for all of its folders.
        private List<string> PickedInList()
        {
            var ticked = _folderList.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
            return ticked.Where(p => !ticked.Any(o => p.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase))).ToList();
        }

        // ---------------- Render ----------------

        public void Render()
        {
            var screen = _app.Screen;
            _signInView.Visibility = screen == Screen.SignIn ? Visibility.Visible : Visibility.Collapsed;
            _setupView.Visibility = screen == Screen.Setup ? Visibility.Visible : Visibility.Collapsed;
            _mainView.Visibility = screen == Screen.Main ? Visibility.Visible : Visibility.Collapsed;
            RenderStatusLine();
            var err = _app.Message?.Kind == MessageKind.Error ? _app.Message.Text : null;
            if (screen == Screen.SignIn)
            {
                _signIn.IsEnabled = !_app.Busy;
                var t = (TextBlock)_signInError;
                t.Text = _app.Busy ? _app.Progress?.Text : err;
                t.SetResourceReference(TextBlock.ForegroundProperty, _app.Busy ? "Muted" : "Danger");
                t.Visibility = string.IsNullOrEmpty(t.Text) ? Visibility.Collapsed : Visibility.Visible;
            }
            else if (screen == Screen.Setup) RenderSetup(err);
            else RenderMain();
        }

        private void RenderStatusLine()
        {
            var signedIn = _app.Session.Auth.SignedIn;
            _signOut.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
            _folders.Visibility = _app.Screen == Screen.Main ? Visibility.Visible : Visibility.Collapsed;
            _folders.IsEnabled = !_app.Busy;
            var host = _app.Settings.GiteaHost;
            if (!signedIn) { _statusText.Text = "Not signed in, " + host; _dot.SetResourceReference(Shape.FillProperty, "Muted"); return; }
            var online = _app.Screen != Screen.Main || _app.Online;
            var queued = _app.Status?.QueuedCheckIns ?? 0;
            _statusText.Text = (online ? "Online" : "Offline") + ", " + host + ", " + _app.Me +
                               (queued > 0 ? ", " + Vault.Plural(queued, "check in") + " waiting" : "");
            _statusText.ToolTip = online
                ? (_app.LiveConnected ? "Connected. The list updates by itself." : "Connected. Live updates are paused, so press Refresh to see changes.")
                : "Could not reach the server. Check that Tailscale is on. You can keep working on files you have checked out.";
            _dot.SetResourceReference(Shape.FillProperty, !online ? "Warning" : _app.LiveConnected ? "Success" : "Muted");
        }

        private void RenderSetup(string err)
        {
            var picking = _app.FolderChoices.Count > 0;
            _setupTitle.Text = _app.ChangingFolders ? "Pick folders to download" : "Set up your vault";
            _setupIntro.Visibility = _app.ChangingFolders ? Visibility.Collapsed : Visibility.Visible;
            _setupPath.Text = _app.SetupPath;
            ((TextBlock)_setupNote).Text = _app.SetupNote ?? "";
            _setupNote.Visibility = string.IsNullOrEmpty(_app.SetupNote) ? Visibility.Collapsed : Visibility.Visible;
            _folderPicker.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
            if (picking && !ReferenceEquals(_shownChoices, _app.FolderChoices))
            {
                _shownChoices = _app.FolderChoices;
                _folderList.Children.Clear();
                foreach (var f in _app.FolderChoices)
                {
                    var depth = f.Count(c => c == '/');
                    var cb = new CheckBox
                    {
                        Content = VaultPaths.FileName(f), Tag = f, IsChecked = _app.PickedFolders.Contains(f, StringComparer.OrdinalIgnoreCase),
                        Margin = new Thickness(depth * 16, 0, 0, 2),
                    };
                    cb.Checked += (s, e) => FolderTicked(f, true);
                    cb.Unchecked += (s, e) => FolderTicked(f, false);
                    _folderList.Children.Add(cb);
                }
                // A parent is ticked only when all of its folders are.
                foreach (var cb in _folderList.Children.OfType<CheckBox>().Where(c => Children((string)c.Tag).Any()).ToList())
                    if (cb.IsChecked != true && Children((string)cb.Tag).All(c => c.IsChecked == true)) Quiet(() => cb.IsChecked = true);
                    else if (cb.IsChecked == true && Children((string)cb.Tag).Any(c => c.IsChecked != true)) Quiet(() => cb.IsChecked = false);
            }
            UpdateSetupButton();
            _setupBtn.IsEnabled = !_app.Busy && (!picking || PickedInList().Count > 0);
            _setupCancel.Visibility = _app.ChangingFolders ? Visibility.Visible : Visibility.Collapsed;
            _setupCancel.IsEnabled = !_app.Busy;
            _folderList.IsEnabled = !_app.Busy;
            _setupProgress.Visibility = _app.Busy ? Visibility.Visible : Visibility.Collapsed;
            RenderProgress(_setupProgressText, _setupProgressBar);
            ((TextBlock)_setupError).Text = err ?? "";
            _setupError.Visibility = err == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private IEnumerable<CheckBox> Children(string folder) =>
            _folderList.Children.OfType<CheckBox>().Where(c => ((string)c.Tag).StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));

        private bool _quiet;

        private void Quiet(Action a)
        {
            _quiet = true;
            try { a(); } finally { _quiet = false; }
        }

        // Ticking a parent ticks its folders. Unticking one folder unticks its parent, because a ticked parent downloads all of it.
        private void FolderTicked(string folder, bool on)
        {
            if (_quiet) return;
            Quiet(() =>
            {
                foreach (var c in Children(folder)) c.IsChecked = on;
                var parent = VaultPaths.Folder(folder);
                var pcb = _folderList.Children.OfType<CheckBox>().FirstOrDefault(c => ((string)c.Tag).Equals(parent, StringComparison.OrdinalIgnoreCase));
                if (pcb != null) pcb.IsChecked = Children(parent).All(c => c.IsChecked == true);
            });
            UpdateSetupButton();
        }

        private void UpdateSetupButton()
        {
            if (_app.FolderChoices.Count == 0) { _setupBtn.Content = "Set up vault"; return; }
            var n = PickedInList().Count;
            _setupBtn.Content = n == 0 ? "Pick at least one folder" : "Download " + Vault.Plural(n, "folder");
            _setupBtn.IsEnabled = !_app.Busy && n > 0;
        }

        private void RenderProgress(TextBlock text, ProgressBar bar)
        {
            var p = _app.Progress;
            text.Text = p?.Text ?? "";
            bar.IsIndeterminate = p == null || p.Total <= 0;
            if (p != null && p.Total > 0) { bar.Maximum = p.Total; bar.Value = p.Done; }
        }

        private void RenderMain()
        {
            var notices = Find<TextBlock>("Notices");
            notices.Text = string.Join("\n", _app.Notices);
            notices.Visibility = _app.Notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _progressPanel.Visibility = _app.Busy ? Visibility.Visible : Visibility.Collapsed;
            RenderProgress(_progressText, _progressBar);
            RenderMessage();
            if (!ReferenceEquals(_shownStatus, _app.Status)) RenderTree();
            RenderToolbar();
            if (_checkInView.Visibility == Visibility.Visible) UpdateCheckInButton();
        }

        private void RenderMessage()
        {
            var m = _app.Message;
            if (m == null || _app.Screen != Screen.Main) { _messagePanel.Visibility = Visibility.Collapsed; return; }
            var (icon, token) = m.Kind == MessageKind.Error ? ("circle-alert", "Danger") : m.Kind == MessageKind.Warning ? ("triangle-alert", "Warning")
                : m.Kind == MessageKind.Success ? ("check", "Success") : ("info", "Info");
            _messageIcon.Content = Theme.Icon(icon, token);
            _messagePanel.SetResourceReference(Border.BorderBrushProperty, token);
            _messageText.Text = m.Text;
            _messageAction.Visibility = m.ActionText == null ? Visibility.Collapsed : Visibility.Visible;
            _messageAction.Content = m.ActionText;
            _messagePanel.Visibility = Visibility.Visible;
        }

        private void RenderTree()
        {
            _shownStatus = _app.Status;
            var st = _app.Status;
            if (st == null)
            {
                _tree.ItemsSource = null;
                _treeEmptyTitle.Text = "Loading your vault";
                _treeEmptyText.Text = "";
                _treeEmpty.Visibility = Visibility.Visible;
                return;
            }
            _nodes = TreeBuilder.Build(st, st.Folders, _expanded);
            foreach (var n in _nodes.SelectMany(x => x.All()).Where(x => x.IsFolder))
                n.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != nameof(Node.IsExpanded)) return;
                    var node = (Node)s;
                    if (node.IsExpanded) _expanded.Add(node.Path); else _expanded.Remove(node.Path);
                };
            if (_selected != null)
            {
                var sel = _nodes.SelectMany(x => x.All()).FirstOrDefault(x => x.Path.Equals(_selected, StringComparison.OrdinalIgnoreCase));
                if (sel != null) sel.IsSelected = true;
            }
            _tree.ItemsSource = _nodes;
            var empty = _nodes.Count == 0;
            _treeEmptyTitle.Text = "The vault is empty";
            _treeEmptyText.Text = "Save a part into a folder under " + _app.Vault?.Root + ", then check it in.";
            _treeEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            RenderDetails();
        }

        private void RenderToolbar()
        {
            var busy = _app.Busy;
            var s = SelectedNode?.Status;
            _getLatest.IsEnabled = !busy;
            _refresh.IsEnabled = !busy;
            _checkOut.IsEnabled = !busy && CanCheckOut(s);
            _checkInBtn.IsEnabled = !busy && _app.CheckInCandidates().Count > 0;
            _undo.IsEnabled = !busy && s != null && s.Tracked && (s.LockMine || s.Modified);
        }

        private int _detailsVersion;

        private void RenderDetails()
        {
            var n = SelectedNode;
            _details.Children.Clear();
            if (n == null) { _detailsPanel.Visibility = Visibility.Collapsed; return; }
            _detailsPanel.Visibility = Visibility.Visible;
            TextBlock Line(string text, string style, Thickness? margin = null)
            {
                var t = new TextBlock { Text = text, Margin = margin ?? new Thickness(0) };
                t.SetResourceReference(FrameworkElement.StyleProperty, style);
                _details.Children.Add(t);
                return t;
            }
            if (n.IsFolder)
            {
                Line(n.Name, "TextTitle");
                var files = n.All().Count(x => !x.IsFolder);
                Line(Vault.Plural(files, "file") + (n.Attention > 0 ? ", " + n.Attention + " to look at" : ""), "TextMuted", new Thickness(0, 4, 0, 0));
                return;
            }
            var s = n.Status;
            var number = s?.Number ?? _app.Rules?.NumberFromName(n.Name);
            if (number != null) Line(number, "TextPartNumber");
            Line(n.Name, "TextBody", new Thickness(0, number != null ? 2 : 0, 0, 0));
            if (!string.IsNullOrWhiteSpace(s?.Description)) Line(s.Description, "TextMuted");
            if (s != null)
            {
                var (icon, token) = Theme.ForStatus(s.Kind);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                var ic = Theme.Icon(icon, token);
                ic.Margin = new Thickness(0, 0, 6, 0);
                row.Children.Add(ic);
                var words = s.Words + (s.Lock != null ? " " + TimeWords.Since(s.Lock.LockedAt) : "");
                var t = new TextBlock { Text = words, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                row.Children.Add(t);
                _details.Children.Add(row);
            }
            var last = Line("", "TextMuted", new Thickness(0, 8, 0, 0));
            last.Visibility = Visibility.Collapsed;
            var version = ++_detailsVersion;
            var vault = _app.Vault;
            if (vault == null || s == null || !s.Tracked) return;
            _ = LoadLast();
            async System.Threading.Tasks.Task LoadLast()
            {
                try
                {
                    var c = await vault.LastChangeAsync(n.Path, System.Threading.CancellationToken.None);
                    if (c == null || version != _detailsVersion) return;
                    last.Text = "Last checked in by " + c.Value.Author + ", " + Ago(c.Value.When) + ": " + c.Value.Comment;
                    last.ToolTip = c.Value.When.ToLocalTime().ToString("f");
                    last.Visibility = Visibility.Visible;
                }
                catch (Exception ex) { Log.Info("Last change: " + ex.Message); }
            }
        }

        public static string Ago(DateTimeOffset when)
        {
            var d = DateTimeOffset.Now - when;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalHours < 1) return Vault.Plural((int)d.TotalMinutes, "minute") + " ago";
            if (d.TotalDays < 1) return Vault.Plural((int)d.TotalHours, "hour") + " ago";
            if (d.TotalDays < 7) return Vault.Plural((int)d.TotalDays, "day") + " ago";
            return when.ToLocalTime().ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}

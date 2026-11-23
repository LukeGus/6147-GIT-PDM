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
    internal sealed class PdmPane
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
            _getLatest = ToolButton("download", "Get latest", "Get the newest version of every file from the server", () => _ = _app.GetLatestAsync());
            _checkOut = ToolButton("pencil", "Check out", "Check out the selected file so you can change it", CheckOutSelected);
            _checkInBtn = ToolButton("upload", "Check in", "Send your changes to the server", OpenCheckIn);
            _undo = ToolButton("undo-2", "Undo", "Undo check out: go back to the last checked in version", UndoSelected);
            _refresh = ToolButton("refresh-cw", "Refresh", "Check the server for changes", () => _ = _app.RefreshAsync(true));
        }

        private static void Safe(Action a)
        {
            try { a(); } catch (Exception ex) { Log.Error("Pane", ex); }
        }

        private void Wire()
        {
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
                Item("pencil", "Check out", CanCheckOut(s), CheckOutSelected);
                Item("upload", "Check in", s != null && (s.LockMine || s.New || s.Modified), OpenCheckIn);
                Item("undo-2", "Undo check out", s != null && s.Tracked && (s.LockMine || s.Modified), UndoSelected);
                m.Items.Add(Sep());
            }
            Item("download", "Get latest", true, () => _ = _app.GetLatestAsync());
            Item("folder-open", n.IsFolder ? "Open folder" : "Show in folder", true, () => _app.OpenFolder(n.Path));
            if (!n.IsFolder && _app.Vault != null && PortalId(n) is long id && id > 0)
                Item("external-link", "Show in the portal", true, () => _app.OpenInPortal(id));
            return m;
        }

        private static long? PortalId(Node n) => n.Status?.PortalId;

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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed partial class PdmPane
    {
        private CancellationTokenSource _search;
        private sealed class SearchResult
        {
            public string Path { get; set; }
            public string Label { get; set; }
            public override string ToString() => Label;
        }

        private void WireSearch()
        {
            var input = Find<TextBox>("FileSearch");
            var list = Find<ListBox>("SearchResults");
            void OpenSelected()
            {
                if (list.SelectedItem is SearchResult row) _ = RunPaneAction(() => OpenSearchFile(row.Path));
            }
            WireComponentDrag(list, source => (Ancestor<ListBoxItem>(source)?.Content as SearchResult)?.Path);
            list.SelectionChanged += (sender, args) => RenderDetails();
            input.TextChanged += (sender, args) => _ = SearchFiles();
            input.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape) input.Clear();
                else if (args.Key == Key.Enter) OpenSelected();
                else if (args.Key == Key.Down && list.Items.Count > 0) list.Focus();
                else return;
                args.Handled = true;
            };
            list.KeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter) OpenSelected();
                else if (args.Key == Key.Escape) { input.Clear(); input.Focus(); }
            };
            list.MouseDoubleClick += (sender, args) =>
            {
                if (Ancestor<ListBoxItem>(args.OriginalSource as DependencyObject) != null) OpenSelected();
            };
        }

        private async Task SearchFiles()
        {
            _search?.Cancel();
            var query = Find<TextBox>("FileSearch").Text.Trim();
            var panel = Find<DockPanel>("SearchPanel");
            var vault = _app.Vault;
            if (!ViewingFiles || query.Length == 0 || vault == null)
            {
                panel.Visibility = Visibility.Collapsed;
                RenderDetails();
                return;
            }
            if (Find<DockPanel>("ReferencesPanel").Visibility == Visibility.Visible) return;
            panel.Visibility = Visibility.Visible;
            using (var cancellation = new CancellationTokenSource())
            {
                _search = cancellation;
                var ct = cancellation.Token;
                var list = Find<ListBox>("SearchResults");
                var status = Find<TextBlock>("SearchStatus");
                var rules = _app.Rules;
                var hits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var terms = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var file in _app.Status?.Files.Values.AsEnumerable() ?? Enumerable.Empty<FileStatus>())
                {
                    if (VaultPaths.IsCad(file.Path) && !file.DeletedLocally && !file.DeletedOnServer &&
                        terms.All(t => (file.Name + " " + file.Description).IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0))
                        hits[file.Path] = file.Description;
                }
                void Display(string empty)
                {
                    var selected = (list.SelectedItem as SearchResult)?.Path;
                    var rows = hits.Select(pair =>
                    {
                        var folders = VaultPaths.Folder(pair.Key).Split('/');
                        var folder = string.Join(" / ", folders.Select((part, index) =>
                            VaultPaths.FileName(string.Join("/", folders.Take(index + 1)))));
                        return new SearchResult { Path = pair.Key, Label = TreeBuilder.FileLabel(pair.Key, pair.Value, rules)
                            + " | " + VaultPaths.Kind(pair.Key) + " | " + folder };
                    }).OrderBy(r => r.Label, StringComparer.OrdinalIgnoreCase).Take(50).ToList();
                    list.ItemsSource = rows;
                    list.SelectedItem = rows.FirstOrDefault(r => r.Path == selected) ?? rows.FirstOrDefault();
                    status.Text = rows.Count == 0 ? empty : Vault.Plural(rows.Count, "result");
                }
                Display("Searching...");
                try
                {
                    if (_app.Status?.Online == true)
                    {
                        await Task.Delay(250, ct);
                        var found = await vault.Portal.SearchAsync(query, ct);
                        if (ct.IsCancellationRequested || vault != _app.Vault) return;
                        foreach (var hit in found ?? Enumerable.Empty<Core.Portal.SearchHit>())
                            if (hit.File != null && !hit.File.Deleted && VaultPaths.IsCad(hit.File.Path) &&
                                _app.Status?.Get(hit.File.Path)?.DeletedLocally != true)
                                hits[hit.File.Path] = hit.File.Description;
                    }
                    Display("No matching files.");
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Info("Search: " + ex.Message);
                    if (!ct.IsCancellationRequested && vault == _app.Vault) Display("No local matches. Server search is unavailable.");
                }
                finally { if (_search == cancellation) _search = null; }
            }
        }

        private async Task<string> PrepareFile(string path)
        {
            var vault = _app.Vault;
            var full = vault.CheckedCadPath(path);
            if (!File.Exists(full))
            {
                await _app.GetLatestAsync();
                if (!File.Exists(full)) throw new PdmException("This file is not available on this PC. Try Get latest.");
            }
            if (VaultPaths.IsLfsPointer(full)) await _app.DownloadAsync(new[] { path });
            if (VaultPaths.IsLfsPointer(full)) throw new PdmException("Connect to the server to download this file.");
            var pending = new Queue<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            pending.Enqueue(full);
            while (pending.Count > 0)
            {
                var batch = new List<string>();
                while (pending.Count > 0)
                {
                    var model = pending.Dequeue();
                    if (!seen.Add(model)) continue;
                    foreach (var child in _app.Host.DirectDependencies(model))
                    {
                        var relative = vault.ToVault(child);
                        if (relative == null || !File.Exists(child) || seen.Contains(child)) continue;
                        if (VaultPaths.IsLfsPointer(child)) batch.Add(relative);
                        else pending.Enqueue(child);
                    }
                }
                if (batch.Count == 0) break;
                await _app.DownloadAsync(batch.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
                foreach (var child in batch.Distinct(StringComparer.OrdinalIgnoreCase).Select(vault.Full))
                {
                    if (VaultPaths.IsLfsPointer(child)) throw new PdmException("Could not download " + Path.GetFileName(child) + ".");
                    pending.Enqueue(child);
                }
            }
            return full;
        }

        private async Task OpenSearchFile(string path)
        {
            if (VaultPaths.IsCad(path)) await PrepareFile(path);
            _app.OpenFile(path);
        }

        private void ShowMaterials(string root)
        {
            _libraryRequest++;
            var rows = Find<StackPanel>("ReferenceRows");
            rows.Children.Clear();
            HideLibraryHeader();
            Find<TextBlock>("ReferencesTitle").Text = "Materials";
            try
            {
                var profiles = MaterialCatalog.Load(root);
                foreach (var profile in profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var text = new TextBlock { Text = profile.Name + " | " + profile.DensityKgM3.ToString("0.##") + " kg/m3",
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4),
                        ToolTip = string.Join("\n", new[] { profile.Filament, profile.PrintSettings, profile.Notes }.Where(s => !string.IsNullOrWhiteSpace(s))) };
                    rows.Children.Add(text);
                }
                if (profiles.Count == 0) rows.Children.Add(new TextBlock { Text = "No shared material profiles yet." });
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        private async Task BreakCheckout(Node node)
        {
            var checkout = node.Status?.Lock;
            if (checkout == null || !_app.IsAdmin) return;
            var form = new InputForm("Break " + checkout.Owner + "'s check out of " + node.Name + "?");
            var reason = form.Text("Reason");
            if (!form.Show("Break check out")) return;
            if (string.IsNullOrWhiteSpace(reason.Text)) throw new PdmException("Enter a reason.");
            var vault = _app.Vault;
            await vault.Portal.BreakCheckoutAsync(checkout.Id, reason.Text.Trim(), default);
            await _app.RefreshAsync(true);
            _app.Show(MessageKind.Success, "Check out released. Any local edits stay on the original PC.");
        }

        private async Task OpenShop()
        {
            var vault = _app.Vault;
            var request = ++_libraryRequest;
            var rows = Find<StackPanel>("ReferenceRows");
            rows.Children.Clear();
            Find<DockPanel>("ReferencesPanel").Visibility = Visibility.Visible;
            HideLibraryHeader();
            Find<TextBlock>("ReferencesTitle").Text = "Done";
            var loading = new TextBlock { Text = "Loading released parts..." };
            rows.Children.Add(loading);
            List<Core.Portal.ShopGroup> groups;
            try { groups = await vault.Portal.ShopAsync(default); }
            catch (Exception ex)
            {
                if (request == _libraryRequest && vault == _app.Vault) loading.Text = ex.Message;
                return;
            }
            if (request != _libraryRequest || vault != _app.Vault) return;
            rows.Children.Clear();
            foreach (var group in groups ?? Enumerable.Empty<Core.Portal.ShopGroup>())
            {
                rows.Children.Add(new TextBlock { Text = group.Process, Style = (Style)_styles["TextTitle"] });
                foreach (var job in group.Items)
                {
                    var label = (job.Description ?? TreeBuilder.FileLabel(job.Path, null, _app.Rules)) +
                        " | Rev " + job.Revision + " | Released by " + job.ReleasedBy + (job.Made ? " | Made" : "");
                    void Add(string text, string path)
                    {
                        var button = new Button { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } };
                        button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");
                        button.Click += (sender, args) => _ = RunPaneAction(async () =>
                        {
                            var copy = await vault.SnapshotAsync(job.Commit, path, default);
                            _app.Host.OpenHistorical(copy, path, vault.Root);
                        });
                        rows.Children.Add(button);
                    }
                    Add(label, job.Path);
                    if (job.PackageStatus == "Pending" || job.PackageStatus == "NeedsAttention")
                    {
                        rows.Children.Add(new TextBlock { Text = job.PackageStatus == "Pending" ? "Exports pending" : "Exports need attention",
                            Style = (Style)_styles["TextMuted"] });
                        if (job.FileId.HasValue && File.Exists(PackageFile(vault, job.FileId.Value, job.ReleaseId)))
                        {
                            var retry = new Button { Content = "Retry exports", HorizontalAlignment = HorizontalAlignment.Left };
                            retry.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
                            retry.Click += (sender, args) => RetryPackage(job.FileId.Value, job.ReleaseId);
                            rows.Children.Add(retry);
                        }
                    }
                    foreach (var drawing in job.DrawingPaths ?? new List<string>())
                        Add("Open drawing: " + TreeBuilder.FileLabel(drawing, null, _app.Rules), drawing);
                }
            }
            if (rows.Children.Count == 0) rows.Children.Add(new TextBlock { Text = "Nothing to make yet." });
        }

        private async Task OpenCard(string path)
        {
            if (!VaultPaths.IsCad(path)) throw new PdmException("Select or open a vault CAD file.");
            var vault = _app.Vault;
            var status = _app.Status?.Get(path);
            var editable = status?.New == true || status?.LockMine == true;
            if (!editable && CanCheckOut(status) && !status.OutOfDate &&
                Ask.Show("Edit data card?", "Check out this file to edit its material, notes, and other properties.",
                    "Check out and edit", "View card"))
            {
                await RequireCheckout(vault, new[] { path });
                editable = true;
            }
            var full = await PrepareFile(path);
            try
            {
                var info = _app.Host.Describe(full) ?? throw new PdmException("Could not open this file.");
                var rules = VaultRules.Load(vault.Root);
                if (editable)
                    _app.Host.EditCard(full, path, rules, info, _app.Me);
                else CardForm.Edit(path, rules, info, _app.Me, true, MaterialCatalog.Load(vault.Root));
            }
            finally { _app.Host.Finish(); _app.SoonRefreshLocal(); }
        }
    }
}

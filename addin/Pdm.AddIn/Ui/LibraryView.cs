using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    // The Library tab: search, categories, recent parts, click or drag to insert, and Add a part.
    internal sealed partial class PdmPane
    {
        private List<LibraryItem> _libraryItems;
        private string _libraryFolder;
        private string _libraryCategory;
        private bool _libraryWired;
        private int _libraryWaiting;

        private StackPanel LibraryHeaderPanel => Find<StackPanel>("LibraryHeader");
        private TextBox LibrarySearchBox => Find<TextBox>("LibrarySearch");

        private void WireLibrary()
        {
            if (_libraryWired) return;
            _libraryWired = true;
            LibrarySearchBox.TextChanged += (s, e) => Safe(() => { if (_libraryItems != null) RenderLibrary(++_libraryRequest); });
            Find<Button>("LibraryAdd").Click += (s, e) => _ = RunPaneAction(AddLibraryPart);
        }

        private void HideLibraryHeader() => LibraryHeaderPanel.Visibility = Visibility.Collapsed;

        internal async Task Library(string folder)
        {
            var vault = _app.Vault;
            if (_app.Busy || vault == null) return;
            WireLibrary();
            var request = ++_libraryRequest;
            var rows = Find<StackPanel>("ReferenceRows");
            rows.Children.Clear();
            Find<DockPanel>("ReferencesPanel").Visibility = Visibility.Visible;
            LibraryHeaderPanel.Visibility = Visibility.Visible;
            Find<TextBlock>("ReferencesTitle").Text = "Library";
            var loading = new TextBlock { Text = "Loading the library..." };
            rows.Children.Add(loading);
            try
            {
                var items = await vault.Portal.LibraryAsync(CancellationToken.None);
                if (request != _libraryRequest || vault != _app.Vault) return;
                _libraryItems = items;
                try { _libraryWaiting = (await vault.Portal.LibraryRequestsAsync(CancellationToken.None)).Count(r => r.Status == "waiting"); }
                catch (Exception ex) { _libraryWaiting = 0; Log.Warn("Library requests: " + ex.Message); }
                if (request != _libraryRequest || vault != _app.Vault) return;
                _libraryFolder = string.Equals(folder, LibraryRoot(vault), StringComparison.OrdinalIgnoreCase) ? null : folder;
                _libraryCategory = null;
                RenderLibrary(request);
            }
            catch (Exception ex)
            {
                if (request != _libraryRequest || vault != _app.Vault) return;
                loading.Text = "Could not load the library.";
                _app.Show(MessageKind.Error, ex.Message);
            }
        }

        private void ShowLibraryCategory(string category)
        {
            _libraryFolder = null;
            _libraryCategory = category;
            LibrarySearchBox.Text = "";
            RenderLibrary(++_libraryRequest);
        }

        private void ShowLibraryHome()
        {
            _libraryFolder = null;
            _libraryCategory = null;
            LibrarySearchBox.Text = "";
            RenderLibrary(++_libraryRequest);
        }

        internal static bool LibraryMatches(LibraryItem item, string query)
        {
            var text = string.Join(" ", item.Name, item.File?.Description, item.File?.Name, item.File?.Number, item.Vendor, item.VendorPn,
                item.Category, item.Group);
            return query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                .All(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void RenderLibrary(int request)
        {
            var vault = _app.Vault;
            if (vault == null || _libraryItems == null) return;
            var rows = Find<StackPanel>("ReferenceRows");
            var title = Find<TextBlock>("ReferencesTitle");
            rows.Children.Clear();
            var items = _libraryItems.Where(i => i.File != null && (i.File.Kind == "part" || i.File.Kind == "assembly")).ToList();
            var query = LibrarySearchBox.Text.Trim();

            void Link(string text, Action click)
            {
                var button = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Left };
                button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");
                button.Click += (s, e) => Safe(click);
                rows.Children.Add(button);
            }
            void Heading(string text) =>
                rows.Children.Add(new TextBlock { Text = text, Style = (Style)_styles["TextTitle"], Margin = new Thickness(0, 8, 0, 2) });
            void Empty(string text) => rows.Children.Add(new TextBlock { Text = text, Style = (Style)_styles["TextMuted"], TextWrapping = TextWrapping.Wrap });

            if (query.Length > 0)
            {
                var found = items.Where(i => LibraryMatches(i, query)).Take(60).ToList();
                title.Text = found.Count == 0 ? "No parts match" : found.Count == 1 ? "1 part" : found.Count + " parts";
                if (found.Count == 0) Empty("Try fewer words, a vendor part number, or a size like 10-32.");
                foreach (var item in found) rows.Children.Add(PartRow(vault, item, request, true));
                return;
            }
            if (_libraryCategory != null || _libraryFolder != null)
            {
                var shown = _libraryCategory != null
                    ? items.Where(i => i.Group + "/" + i.Category == _libraryCategory).ToList()
                    : items.Where(i => i.File.Path.StartsWith(_libraryFolder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)).ToList();
                title.Text = _libraryCategory != null ? _libraryCategory.Substring(_libraryCategory.IndexOf('/') + 1) : VaultPaths.FileName(_libraryFolder);
                Link("All categories", ShowLibraryHome);
                var folders = shown.Select(i => VaultPaths.Folder(i.File.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var uploadTo = _libraryFolder ?? (folders.Count == 1 ? folders[0] : null);
                if (uploadTo != null && CanUpload(uploadTo)) rows.Children.Add(FolderUploadButton(uploadTo));
                if (shown.Count == 0) Empty("No parts here yet.");
                foreach (var item in shown) rows.Children.Add(PartRow(vault, item, request, false));
                return;
            }

            title.Text = "Library";
            if (_libraryWaiting > 0)
            {
                Heading("Waiting to be added");
                Empty(_libraryWaiting == 1 ? "1 part from the website is waiting to be made into a SOLIDWORKS part."
                    : _libraryWaiting + " parts from the website are waiting to be made into SOLIDWORKS parts.");
                var make = new Button { Content = "Make them now", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
                make.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
                make.Click += (s, e) => _ = RunPaneAction(MakeWaitingParts);
                rows.Children.Add(make);
            }
            var byPath = items.ToDictionary(i => i.File.Path, StringComparer.OrdinalIgnoreCase);
            var recent = ProfileState.Load(vault.DataDir).RecentLibrary.Select(p => byPath.TryGetValue(p, out var i) ? i : null)
                .Where(i => i != null).ToList();
            if (recent.Count > 0)
            {
                Heading("Recent");
                foreach (var item in recent) rows.Children.Add(PartRow(vault, item, request, false));
            }
            if (items.Count == 0) Empty("The library is empty. Use Add a part to bring in a STEP file from a vendor site.");
            foreach (var group in items.GroupBy(i => i.Group).OrderBy(g => g.Key == LibraryFieldGroup ? 1 : 0).ThenBy(g => g.Key))
            {
                Heading(group.Key);
                foreach (var category in group.GroupBy(i => i.Category).OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var key = group.Key + "/" + category.Key;
                    var content = new DockPanel();
                    var count = new TextBlock { Text = category.Count().ToString(), Style = (Style)_styles["TextMuted"] };
                    DockPanel.SetDock(count, Dock.Right);
                    content.Children.Add(count);
                    content.Children.Add(new TextBlock { Text = category.Key });
                    var button = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        ToolTip = "Show " + category.Key };
                    button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");
                    button.Click += (s, e) => Safe(() => ShowLibraryCategory(key));
                    rows.Children.Add(button);
                }
            }
            Heading("More");
            Link("Materials", () => ShowMaterials(vault.Root));
        }

        private const string LibraryFieldGroup = "Field and KoP";

        private Button PartRow(Vault vault, LibraryItem item, int request, bool showCategory)
        {
            var path = item.File.Path;
            var full = vault.Full(path);
            if (vault.ToVault(full) != path) throw new PdmException("Invalid library path.");
            var content = new DockPanel();
            var picture = new Image { Width = 64, Height = 48, Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
            DockPanel.SetDock(picture, Dock.Right);
            content.Children.Add(picture);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.Name ?? TreeBuilder.FileLabel(path, item.File.Description, _app.Rules),
                TextTrimming = TextTrimming.CharacterEllipsis });
            var detail = string.Join(" ", new[] { item.Vendor, item.VendorPn }.Where(s => !string.IsNullOrEmpty(s)));
            if (showCategory) detail = string.Join(", ", new[] { detail, item.Category }.Where(s => s.Length > 0));
            if (detail.Length > 0) text.Children.Add(new TextBlock { Text = detail, Style = (Style)_styles["TextMuted"], TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(text);
            var button = new Button { Content = content, ToolTip = "Click to insert or drag into an assembly",
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 1, 0, 1) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "BtnLink");

            var menu = new ContextMenu();
            void Item(string header, Action click)
            {
                var entry = new MenuItem { Header = header };
                entry.Click += (s, e) => Safe(click);
                menu.Items.Add(entry);
            }
            Item("Data card", () => _ = RunPaneAction(() => OpenCard(path)));
            if (!string.IsNullOrEmpty(item.Source) && LibraryImport.IsHttps(item.Source))
                Item("Open vendor page", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Source) { UseShellExecute = true }));
            if (!string.IsNullOrEmpty(item.File.Number)) Item("Copy part number", () => Clipboard.SetText(item.File.Number));
            button.ContextMenu = menu;

            async Task<bool> Ready()
            {
                if (vault != _app.Vault || _app.Busy) return false;
                await PrepareFile(path);
                return vault == _app.Vault && File.Exists(full) && !VaultPaths.IsLfsPointer(full);
            }
            button.Click += async (s, e) =>
            {
                try
                {
                    if (!await Ready()) return;
                    _app.Host.InsertComponent(full);
                    RememberLibrary(vault, path);
                }
                catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
            };
            WireComponentDrag(button, _ =>
            {
                RememberLibrary(vault, path);
                return path;
            });
            _ = LoadPreview(vault, item.PreviewOid, picture, request);
            return button;
        }

        private static void RememberLibrary(Vault vault, string path)
        {
            try
            {
                var state = ProfileState.Load(vault.DataDir);
                state.AddRecentLibrary(path);
                state.Save(vault.DataDir);
            }
            catch (Exception ex) { Log.Warn("Recent library: " + ex.Message); }
        }

        private async Task LoadPreview(Vault vault, string oid, Image target, int request)
        {
            if (string.IsNullOrEmpty(oid)) return;
            await _previewSlots.WaitAsync();
            try
            {
                if (request != _libraryRequest || vault != _app.Vault) return;
                if (!_libraryPreviews.TryGetValue(oid, out var cached))
                {
                    var png = await vault.Portal.PreviewAsync(oid, default);
                    if (png == null || request != _libraryRequest || vault != _app.Vault) return;
                    using (var stream = new MemoryStream(png))
                    {
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.DecodePixelWidth = 128;
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        if (_libraryPreviews.Count >= 256) _libraryPreviews.Remove(_libraryPreviews.Keys.First());
                        _libraryPreviews[oid] = cached = bitmap;
                    }
                }
                target.Source = cached;
                target.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { Log.Warn("Library preview: " + ex.Message); }
            finally { _previewSlots.Release(); }
        }

        private async Task AddLibraryPart()
        {
            var vault = _app.Vault;
            if (vault == null) return;
            if (!_app.Online) throw new PdmException("Connect to the server to add a part.");
            var form = new InputForm("Add a part to the library");
            form.Note("Download the STEP file from the vendor's product page and pick it here, or paste a direct link to a .step or .zip file. " +
                      "Vendor CAD is for team use only.");
            var file = form.FilePick("STEP or ZIP file", "STEP or ZIP (*.step;*.stp;*.zip)|*.step;*.stp;*.zip");
            var url = form.Text("Or a download link");
            var vendor = form.Editable("Vendor", LibraryImport.Vendors);
            var pn = form.Text("Vendor part number");
            var name = form.Text("Name");
            var category = form.Choice("Category", LibraryImport.Categories);
            var materials = _app.Rules?.Lists != null && _app.Rules.Lists.TryGetValue("Material", out var list) ? list : new List<string>();
            var material = form.Editable("Material", materials, "Mixed");
            var page = form.Text("Product page link (optional)");
            LibraryImportRequest req = null;
            var ok = form.Show("Add part", () =>
            {
                req = new LibraryImportRequest
                {
                    File = file.Text.Trim().Trim('"'), Url = url.Text.Trim(), Vendor = vendor.Text.Trim(), VendorPn = pn.Text.Trim(),
                    Name = name.Text.Trim(), Category = (string)category.SelectedItem ?? "", Material = material.Text.Trim(),
                    SourcePage = page.Text.Trim(),
                };
                var problems = LibraryImport.Problems(req);
                if (problems.Count > 0) return problems[0];
                if (req.File.Length > 0 && !File.Exists(req.File)) return "That file is not on this PC.";
                var same = _libraryItems?.FirstOrDefault(i => string.Equals(i.Vendor, req.Vendor, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(i.VendorPn, req.VendorPn, StringComparison.OrdinalIgnoreCase));
                return same == null ? null : "This part is already in the library: " + (same.Name ?? same.File.Description ?? same.File.Name) + ".";
            });
            if (!ok) return;
            // Same queue as the website, so a part asked for in either place is made the same way.
            var request = await vault.Portal.CreateLibraryRequestAsync(req, CancellationToken.None);
            if (req.File.Length > 0)
            {
                try { await vault.Portal.UploadLibraryRequestFileAsync(request.Id, req.File, CancellationToken.None); }
                catch
                {
                    try { await vault.Portal.DeleteLibraryRequestAsync(request.Id, CancellationToken.None); }
                    catch (Exception ex) { Log.Warn("Library request: " + ex.Message); }
                    throw;
                }
            }
            var path = await MakeLibraryRequest(vault, request);
            if (path == null) return;
            await Library(LibraryRoot(vault));
            ShowLibraryCategory(LibraryGroupKey(req.Category));
        }

        // Parts asked for on the website wait here until someone with SOLIDWORKS makes them.
        private async Task MakeWaitingParts()
        {
            var vault = _app.Vault;
            if (vault == null) return;
            if (!_app.Online) throw new PdmException("Connect to the server to make library parts.");
            var waiting = (await vault.Portal.LibraryRequestsAsync(CancellationToken.None)).Where(r => r.Status == "waiting").ToList();
            if (waiting.Count == 0) { _app.Show(MessageKind.Info, "No parts are waiting."); return; }
            var made = 0;
            var failed = new List<string>();
            foreach (var r in waiting)
            {
                try { if (await MakeLibraryRequest(vault, r) != null) made++; }
                catch (Exception ex) { failed.Add(r.Name + ": " + ex.Message); }
            }
            await Library(LibraryRoot(vault));
            if (failed.Count > 0)
                _app.Show(MessageKind.Warning, "Made " + made + " of " + waiting.Count + " parts. " + string.Join(" ", failed));
            else _app.Show(MessageKind.Success, "Made " + made + (made == 1 ? " part." : " parts.") +
                " Open them to check them, then release them from the Files tab.");
        }

        // Takes the request, makes the part, checks it in and tells the portal. Returns the new path, or null if skipped.
        private async Task<string> MakeLibraryRequest(Vault vault, LibraryRequest request)
        {
            try { request = await vault.Portal.ClaimLibraryRequestAsync(request.Id, CancellationToken.None); }
            catch (PdmException ex) when (!(ex is Frc6147.Pdm.Core.Auth.SignInNeededException) && !(ex is Frc6147.Pdm.Core.Auth.OfflineException)) { Log.Warn("Library claim: " + ex.Message); return null; }
            var req = new LibraryImportRequest
            {
                Vendor = request.Vendor, VendorPn = request.VendorPn, Name = request.Name, Category = request.Category,
                Material = request.Material ?? "", SourcePage = request.SourcePage ?? "", Url = request.Url ?? "",
            };
            try
            {
                var path = await ImportLibraryPart(vault, req, request);
                await vault.Portal.FinishLibraryRequestAsync(request.Id, path, null, CancellationToken.None);
                _app.Show(MessageKind.Success, "Added " + req.Name + " to the library. Open it to check it, then release it from the Files tab.");
                return path;
            }
            catch (Exception ex)
            {
                try { await vault.Portal.FinishLibraryRequestAsync(request.Id, null, ex.Message, CancellationToken.None); }
                catch (Exception finish) { Log.Warn("Library finish: " + finish.Message); }
                throw;
            }
        }

        private async Task<string> ImportLibraryPart(Vault vault, LibraryImportRequest req, LibraryRequest request)
        {
            var settings = vault.Settings;
            var root = LibraryRoot(vault);
            var sub = _app.Rules?.Subsystems.FirstOrDefault(s => string.Equals(s.Folder.TrimEnd('/'), root, StringComparison.OrdinalIgnoreCase))
                ?? throw new PdmException("The vault has no Library subsystem. Ask an admin.");
            var work = Path.Combine(vault.DataDir, "library-import", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string target = null;
            try
            {
                long downloadLimit = settings.LibraryMaxDownloadMb * 1024L * 1024L;
                var source = Path.Combine(work, "download");
                _app.Show(MessageKind.Info, "Getting the CAD file for " + req.Name + "...");
                if (!string.IsNullOrEmpty(request.FileName))
                    await vault.Portal.DownloadLibraryRequestFileAsync(request.Id, source, CancellationToken.None);
                else
                    using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                    {
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("6147-PDM/1.0");
                        await LibraryImport.DownloadAsync(http, req.Url, source, downloadLimit, CancellationToken.None);
                    }
                if (new FileInfo(source).Length > downloadLimit) throw new PdmException("This file is too big for the library.");
                var step = Path.Combine(work, "source.step");
                if (LibraryImport.IsZip(source))
                {
                    var entries = LibraryImport.StepEntries(source);
                    if (entries.Count == 0) throw new PdmException("There is no STEP file in this ZIP.");
                    var entry = entries[0];
                    if (entries.Count > 1)
                    {
                        var pick = new InputForm("Pick the STEP file for " + req.Name);
                        var choice = pick.Choice("This ZIP has more than one STEP file. Which one is the part?", entries);
                        if (!pick.Show("Use this file")) throw new PdmException("No STEP file was picked from the ZIP.");
                        entry = (string)choice.SelectedItem;
                    }
                    LibraryImport.ExtractEntry(source, entry, step, downloadLimit);
                }
                else File.Copy(source, step, true);
                if (!LibraryImport.IsStepFile(step))
                    throw new PdmException("This is not a STEP file. The vendor site may have sent a web page. Download the STEP in a browser and add it again.");
                var sha = LibraryImport.Sha256(step);

                var number = await vault.Portal.ReserveNumberAsync(sub.Code, "part", req.Name, CancellationToken.None);
                var folder = LibraryImport.TargetFolder(root, req.Category);
                var path = folder + "/" + LibraryImport.FileName(number, req);
                target = vault.Full(path);
                if (vault.ToVault(target) != path) throw new PdmException("Pick a shorter name.");
                if (File.Exists(target)) throw new PdmException("A file with this name already exists.");
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                var template = await vault.ApprovedTemplateAsync("prtdot", CancellationToken.None)
                    ?? throw new PdmException("The team part template is missing. Run Get latest, then try again.");
                _app.Show(MessageKind.Info, "Converting " + req.Name + " in SOLIDWORKS. Big parts can take a few minutes.");
                _app.Host.MakeLibraryPart(step, target, template, LibraryImport.Card(number, req, sha));
                var limit = (req.Category == "Motion/Swerve" ? settings.LibraryMaxModuleMb : settings.LibraryMaxPartMb) * 1024L * 1024L;
                if (new FileInfo(target).Length > limit)
                    throw new PdmException("The SOLIDWORKS part is too big for the library (over " + limit / 1024 / 1024 + " MB). Try a simpler STEP file.");
                // From here the part stays in the vault, so a failed check in can be tried again from the Files tab.
                target = null;
                var error = await _app.CheckInAsync(new CheckInRequest
                {
                    Files = new List<string> { path },
                    Comment = "Add " + req.Vendor + " " + req.VendorPn + " to the library",
                });
                if (error != null) throw new PdmException(error);
                return path;
            }
            finally
            {
                if (target != null && File.Exists(target))
                    try { File.Delete(target); } catch (IOException) { }
                try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // "Electronics/Motors" is shown as group Electronics, category Motors. "Other" has no group folder.
        private static string LibraryGroupKey(string category) => category.IndexOf('/') >= 0 ? category : "Other/Other";
    }
}

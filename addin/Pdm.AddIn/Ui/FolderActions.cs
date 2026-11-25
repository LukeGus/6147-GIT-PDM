using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private void WireComponentDrag(FrameworkElement surface, Func<DependencyObject, string> pathFromSource)
        {
            Point start = default;
            string path = null;
            surface.PreviewMouseLeftButtonDown += (sender, e) =>
            {
                path = pathFromSource(e.OriginalSource as DependencyObject);
                start = e.GetPosition(surface);
            };
            surface.PreviewMouseLeftButtonUp += (sender, e) => path = null;
            surface.PreviewMouseMove += async (sender, e) =>
            {
                if (path == null || e.LeftButton != MouseButtonState.Pressed || _app.Busy || _paneAction) return;
                var delta = e.GetPosition(surface) - start;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                var selected = path;
                path = null;
                if (VaultPaths.Kind(selected) != "part" && VaultPaths.Kind(selected) != "assembly") return;
                e.Handled = true;
                await RunPaneAction(async () =>
                {
                    var vault = _app.Vault;
                    var target = _app.Host.ActivePath;
                    _app.Host.InsertTarget();
                    var full = await PrepareFile(selected);
                    if (vault != _app.Vault || target != _app.Host.ActivePath || Mouse.LeftButton != MouseButtonState.Pressed) return;
                    _app.Host.InsertTarget();
                    DragDrop.DoDragDrop(surface, new DataObject(DataFormats.FileDrop, new[] { full }), DragDropEffects.Copy);
                });
            };
        }

        private bool CanUpload(string folder) =>
            _app.Vault != null && !string.IsNullOrEmpty(folder) && folder.Split('/').All(FolderRules.ValidName) &&
            _app.Rules?.SubsystemFor(folder + "/") != null;

        private Button FolderUploadButton(string folder)
        {
            var button = new Button { Content = "Upload CAD files", HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 4) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
            button.Click += (sender, e) => _ = RunPaneAction(() => UploadFolder(folder));
            return button;
        }

        private async Task UploadFolder(string folder)
        {
            var vault = _app.Vault;
            if (!CanUpload(folder)) throw new PdmException("Choose a subsystem folder.");
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Upload CAD files to " + folder, Multiselect = true, CheckFileExists = true,
                Filter = "SOLIDWORKS CAD (*.sldprt;*.sldasm;*.slddrw)|*.sldprt;*.sldasm;*.slddrw"
            };
            if (picker.ShowDialog() != true) return;
            var files = picker.FileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Any(file => !VaultPaths.IsCad(file) || VaultPaths.IsLfsPointer(file) || vault.ToVault(file) != null))
                throw new PdmException("Choose native SOLIDWORKS files outside this vault.");
            if (_app.Host.UnsavedAmong(files).Count > 0)
                throw new PdmException("Save the source files before uploading them.");
            var sub = _app.Rules.SubsystemFor(folder + "/");
            var dependencies = files.ToDictionary(file => file, file => _app.Host.DirectDependencies(file), StringComparer.OrdinalIgnoreCase);
            foreach (var pair in dependencies)
            {
                var missing = pair.Value.FirstOrDefault(child => !dependencies.ContainsKey(child) && vault.ToVault(child) == null);
                if (missing != null)
                    throw new PdmException("Include " + Path.GetFileName(missing) + ", used by " + Path.GetFileName(pair.Key) + ".");
            }

            var form = new InputForm("Upload CAD files");
            var comment = form.Text("Check-in comment", "Add " + Vault.Plural(files.Count, "CAD file") + " to " + folder);
            if (!form.Show("Upload and check in", () => string.IsNullOrWhiteSpace(comment.Text) ? "Enter a check-in comment." : null)) return;
            var season = await vault.Portal.ActiveSeasonAsync(default);
            var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var numbers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in files.OrderBy(file => VaultPaths.Kind(file) == "drawing"))
            {
                var kind = VaultPaths.Kind(source);
                var name = Path.GetFileNameWithoutExtension(source);
                var oldNumber = _app.Rules.NumberFromName(name);
                if (oldNumber != null && name.Length > oldNumber.Length) name = name.Substring(oldNumber.Length).Trim();
                string number;
                if (kind == "drawing")
                {
                    var model = dependencies[source].FirstOrDefault(child => VaultPaths.Kind(child) == "part" || VaultPaths.Kind(child) == "assembly");
                    number = model == null ? null : numbers.TryGetValue(model, out var imported) ? imported : _app.Rules.NumberFromName(Path.GetFileName(model));
                    if (number == null) throw new PdmException("Include the model used by " + Path.GetFileName(source) + ".");
                }
                else number = await vault.Portal.ReserveNumberAsync(sub.Code, kind, name, default, season);
                var target = vault.CheckedCadPath(DesignRules.NamedFile(folder, number, name, kind));
                if (File.Exists(target) || copies.Values.Contains(target, StringComparer.OrdinalIgnoreCase))
                    throw new PdmException("That destination is already in use. " + Path.GetFileName(target));
                copies.Add(source, target);
                numbers.Add(source, number);
                names.Add(source, name);
            }

            var created = new List<string>();
            try
            {
                foreach (var pair in copies)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(pair.Value));
                    File.Copy(pair.Key, pair.Value, false);
                    created.Add(pair.Value);
                    new FileInfo(pair.Value).IsReadOnly = false;
                }
                foreach (var pair in copies)
                {
                    foreach (var child in dependencies[pair.Key])
                        if (copies.TryGetValue(child, out var replacement))
                            _app.Host.RepointClosed(pair.Value, child, replacement);
                    _app.Host.WriteProperties(pair.Value, new Dictionary<string, string>
                    {
                        ["Number"] = numbers[pair.Key], ["Description"] = names[pair.Key], ["Designer"] = _app.Me,
                        ["Subsystem"] = sub.Code, ["State"] = "Work in progress", ["Revision"] = ""
                    });
                    _app.Host.Finish();
                }
            }
            catch
            {
                _app.Host.Finish();
                foreach (var file in created) File.Delete(file);
                throw;
            }

            var error = await _app.CheckInAsync(new CheckInRequest
            {
                Files = created.Select(vault.ToVault).ToList(), Comment = comment.Text.Trim()
            });
            if (error != null)
                throw new PdmException(error + "\nThe imported files are in the vault folder. Review their data cards and run Check in.");
            if (_libraryTab.IsChecked == true) await Library(folder);
        }
    }
}

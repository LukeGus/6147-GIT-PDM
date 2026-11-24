using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed partial class PdmPane
    {
        internal async Task MoveDesign(Node node, long id)
        {
            var vault = _app.Vault;
            var restore = new List<string>();
            string startingCommit = null, destination = null, tempCopy = null;
            bool changed = false, committed = false;
            try
            {
                var source = vault.CheckedCadPath(node.Path);
                var rules = VaultRules.Load(vault.Root);
                var form = new InputForm("Rename or move");
                var number = rules.NumberFromName(node.Status.Name) ?? throw new PdmException("This file needs a part number.");
                var desc = form.Text("Description", Path.GetFileNameWithoutExtension(source).Substring(number.Length).Trim());
                var folder = form.Text("Vault folder", VaultPaths.Folder(node.Path));
                if (!form.Show("Review affected files")) return;
                if (string.IsNullOrWhiteSpace(desc.Text) || desc.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new PdmException("Enter a valid description.");
                var path = folder.Text.Trim().Replace('\\', '/').TrimEnd('/') + "/" + number + " " + desc.Text.Trim() + Path.GetExtension(source);
                var target = vault.CheckedCadPath(path);
                if (File.Exists(target) || !Directory.Exists(Path.GetDirectoryName(target))) throw new PdmException("Choose an existing folder and an unused name.");
                var indexed = await vault.Portal.ReferencesAsync(id, false, default) ?? throw new PdmException("Could not find the files that use this file.");
                var parents = indexed.Select(r => vault.CheckedCadPath(r.Path)).Concat(_app.Host.OpenParents(source)
                    .Where(p => _app.Host.DirectDependencies(p).Contains(source, StringComparer.OrdinalIgnoreCase)))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var paths = parents.Select(vault.ToVault).Concat(new[] { node.Path }).ToList();
                var status = await vault.StatusAsync(true, default);
                foreach (var p in paths)
                {
                    DesignRules.CheckMove(status.Get(p));
                }
                if (_app.Host.UnsavedAmong(paths.Select(vault.Full)).Count > 0) throw new PdmException("Save and check in your changes first.");
                if (!Ask.Show("Move to " + path + "?", "These files will close and check in together:\n" + string.Join("\n", paths), "Move files", "Cancel")) return;
                await RequireCheckout(vault, paths);
                var direct = parents.Where(p => _app.Host.DirectDependencies(p).Contains(source, StringComparer.OrdinalIgnoreCase)).ToList();
                if (indexed.Any(r => !direct.Contains(vault.Full(r.Path), StringComparer.OrdinalIgnoreCase)))
                    throw new PdmException("The portal and SOLIDWORKS disagree about a reference. Check in the parents and try again.");
                restore.AddRange(direct.Select(vault.ToVault).Concat(new[] { node.Path }));
                restore.AddRange(restore.ToList().Select(VaultPaths.MetaFor).Where(p => File.Exists(vault.Full(p))));
                var preflight = await vault.Git.CheckAsync(vault.Root, new[] { "status", "--porcelain", "--" }.Concat(restore));
                if (!string.IsNullOrWhiteSpace(preflight.Out)) throw new PdmException("Check in changes to the files and their data cards first.");
                startingCommit = (await vault.Git.CheckAsync(vault.Root, new[] { "rev-parse", "HEAD" })).Out.Trim();
                foreach (var p in parents.OrderByDescending(p => _app.Host.Dependencies(p).Count)) _app.Host.CloseClean(p);
                if (File.Exists(target) || File.Exists(vault.Full(VaultPaths.MetaFor(path)))) throw new PdmException("The destination is already in use.");
                destination = path;
                changed = true;
                _app.Host.CopyCad(source, target);
                _app.Host.CloseClean(source);
                tempCopy = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Move(target, tempCopy);
                await vault.Git.CheckAsync(vault.Root, new[] { "mv", "--", node.Path, path });
                File.Replace(tempCopy, target, null);
                foreach (var p in direct) _app.Host.RepointClosed(p, source, target);
                var oldMeta = VaultPaths.MetaFor(node.Path);
                if (File.Exists(vault.Full(oldMeta))) await vault.Git.CheckAsync(vault.Root, new[] { "rm", "--", oldMeta });
                _app.Host.WriteProperties(target, new Dictionary<string,string> { ["Description"] = desc.Text.Trim(),
                    ["Subsystem"] = rules.SubsystemFor(path)?.Code ?? node.Status.Number?.Split('-').ElementAtOrDefault(2) ?? "" });
                foreach (var p in direct)
                    if (!_app.Host.DirectDependencies(p).Contains(target, StringComparer.OrdinalIgnoreCase))
                        throw new PdmException("Check the reference in " + Path.GetFileName(p) + " before checking in.");
                var error = await _app.CheckInAsync(new CheckInRequest { MovedFrom = node.Path, MovedTo = path, Files = direct.Select(vault.ToVault).Concat(new[] { path }).ToList(),
                    Comment = "Move " + node.Path + " to " + path });
                if (error != null) throw new PdmException(error);
                committed = true;
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                if (changed && !committed)
                {
                    try
                    {
                        _app.Host.Finish();
                        var head = await vault.Git.CheckAsync(vault.Root, new[] { "rev-parse", "HEAD" });
                        var open = _app.Host.OpenDocs();
                        if (head.Out.Trim() != startingCommit || restore.Concat(new[] { destination }).Any(p => open.ContainsKey(vault.Full(p))))
                            throw new PdmException("The current version or open documents changed.");
                        foreach (var newPath in new[] { destination, VaultPaths.MetaFor(destination) })
                        {
                            if ((await vault.Git.RunAsync(vault.Root, new[] { "ls-files", "--error-unmatch", "--", newPath })).Ok)
                                restore.Add(newPath);
                            else if (File.Exists(vault.Full(newPath))) File.Delete(vault.Full(newPath));
                        }
                        await vault.Git.CheckAsync(vault.Root, new[] { "restore", "--source=" + startingCommit, "--worktree", "--staged", "--" }.Concat(restore));
                        if (tempCopy != null && File.Exists(tempCopy)) File.Delete(tempCopy);
                        message += "\nThe original files are in place. They are still checked out.";
                    }
                    catch (Exception recovery) { message += "\nReview the changed files before checking in: " + string.Join(", ", restore) + ". " + recovery.Message; }
                }
                _app.Show(MessageKind.Error, message);
            }
            finally { _app.Host.Finish(); _app.SoonRefreshLocal(); }
        }

        internal async Task CopyDesign(Node node)
        {
            try
            {
                var vault = _app.Vault;
                var rules = VaultRules.Load(vault.Root);
                var source = vault.CheckedCadPath(node.Path);
                if (VaultPaths.IsLfsPointer(source)) await vault.DownloadAsync(new[] { node.Path }, null, default);
                var children = _app.Host.Dependencies(source).Select(vault.ToVault).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (children.Any(p => p == null)) throw new PdmException("This assembly uses a file outside the vault.");
                var form = new InputForm("Copy design");
                var dest = form.Choice("Destination subsystem", rules.Subsystems.Select(s => s.Name));
                var choice = form.Multiple("Children to copy", children);
                var folder = form.Text("Folder inside subsystem (optional)");
                if (!form.Show("Reserve numbers")) return;
                var sub = rules.Subsystems[dest.SelectedIndex];
                var edges = new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var assembly in children.Concat(new[] { node.Path }).Where(p => VaultPaths.Kind(p) == "assembly"))
                {
                    if (VaultPaths.IsLfsPointer(vault.Full(assembly))) await vault.DownloadAsync(new[] { assembly }, null, default);
                    edges[assembly] = _app.Host.DirectDependencies(vault.Full(assembly)).Select(vault.ToVault).Where(p => p != null).ToList();
                }
                var paths = DesignRules.CopySet(node.Path, choice.SelectedItems.Cast<string>(), edges);
                var mapping = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                var edits = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in paths)
                {
                    var description = Path.GetFileNameWithoutExtension(path);
                    var old = rules.NumberFromName(description);
                    if (old != null) description = description.Substring(old.Length).Trim();
                    var kind = VaultPaths.Kind(path);
                    if (kind != "part" && kind != "assembly") throw new PdmException("Choose vault parts and assemblies.");
                    var num = await vault.Portal.ReserveNumberAsync(sub.Code, kind, description, default);
                    var relative = sub.Folder + "/" + (folder.Text.Trim().Length == 0 ? "" : folder.Text.Trim().Replace('\\','/') + "/") +
                        num + " " + description + Path.GetExtension(path);
                    mapping[path] = vault.CheckedCadPath(relative);
                    edits[path] = num;
                    if (File.Exists(mapping[path])) throw new PdmException("A copy already exists at " + relative + ".");
                }
                if (!Ask.Show("Create these copies?", string.Join("\n", mapping.Select(p => p.Key + "\n  " + vault.ToVault(p.Value))), "Copy design", "Cancel")) return;
                foreach (var p in mapping.Keys)
                {
                    var original = vault.CheckedCadPath(p);
                    if (VaultPaths.IsLfsPointer(original)) await vault.DownloadAsync(new[] { p }, null, default);
                    Directory.CreateDirectory(Path.GetDirectoryName(mapping[p]));
                    _app.Host.CopyCad(original, mapping[p]);
                }
                foreach (var p in paths)
                {
                    foreach (var child in _app.Host.DirectDependencies(mapping[p]))
                        if (mapping.TryGetValue(vault.ToVault(child) ?? "", out var copy))
                            _app.Host.RepointClosed(mapping[p], child, copy);
                    _app.Host.WriteProperties(mapping[p], new Dictionary<string,string> { ["Number"] = edits[p], ["Subsystem"] = sub.Code,
                        ["Designer"] = _app.Me, ["Revision"] = "", ["State"] = "Work in progress" });
                    _app.Host.Finish();
                }
                var actual = _app.Host.Dependencies(mapping[node.Path]);
                foreach (var child in paths.Where(p => p != node.Path))
                    if (!actual.Contains(mapping[child], StringComparer.OrdinalIgnoreCase))
                        throw new PdmException("The assembly does not reference the copy of " + child + ". Include its parent assembly when copying.");
                _app.Host.Open(mapping[node.Path]);
                await _app.CheckInAsync(new CheckInRequest { Files = mapping.Values.Select(vault.ToVault).ToList(),
                    Comment = "Copy design from " + node.Path });
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
            finally { _app.Host.Finish(); _app.SoonRefreshLocal(); }
        }
    }
}

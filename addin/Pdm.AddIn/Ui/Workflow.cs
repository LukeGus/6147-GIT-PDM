using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed partial class PdmPane
    {
        private sealed class Package
        {
            public Package() { }
            public string Revision { get; set; }
            public string Commit { get; set; }
            public string Oid { get; set; }
            public string LockId { get; set; }
            public Dictionary<string, string> Locks { get; set; }
            public Dictionary<string, string> DrawingOids { get; set; }
            public string Comment { get; set; }
            public string Folder { get; set; }
            public long FileId { get; set; }
        }

        internal async Task Revise(Node node, long id)
        {
            try
            {
                var form = new InputForm("Revise " + VaultPaths.FileName(node.Path));
                var reason = form.Text("Why does it need a change?");
                if (!form.Show("Revise")) return;
                if (string.IsNullOrWhiteSpace(reason.Text)) throw new PdmException("Enter a reason to revise.");
                var vault = _app.Vault;
                var releases = await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + id + "/releases", default);
                var current = releases?.FirstOrDefault();
                var paths = (current?.DrawingPaths ?? new List<string>()).Append(current?.Path ?? node.Path).Distinct().ToList();
                await RequireCheckout(vault, paths);
                await vault.Portal.PostAsync<FileSummary>("/files/" + id + "/revise", new { reason = reason.Text.Trim() }, default);
                try
                {
                    foreach (var path in paths)
                        _app.Host.WriteProperties(vault.CheckedCadPath(path), new Dictionary<string, string> { ["State"] = "Work in progress" });
                }
                finally { _app.Host.Finish(); }
                _app.Show(MessageKind.Info, "Make your changes, then check in.");
                _app.SoonRefresh(true);
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        private static async Task RequireCheckout(Vault vault, IList<string> paths)
        {
            var result = await vault.CheckOutAsync(paths, null, default);
            if (!result.Ok) throw new PdmException(string.Join("\n", result.Problems.Concat(result.OutOfDate.Select(p => "Get latest for " + p + "."))));
        }

        private bool _publishing;
        internal async Task Release(Node node, long id)
        {
            if (_publishing || _app.Busy) return;
            _publishing = true;
            var before = new Dictionary<string, Dictionary<string, string>>();
            try
            {
                var vault = _app.Vault;
                var root = Path.Combine(vault.DataDir, "shop");
                Directory.CreateDirectory(root);
                var pending = Path.Combine(root, id + ".json");
                Package job;
                if (File.Exists(pending))
                    job = JsonSerializer.Deserialize<Package>(File.ReadAllText(pending));
                else
                {
                    var detail = await vault.Portal.FileByPathAsync(node.Path, default);
                    if (detail?.File?.Id != id || detail.File.State != "WorkInProgress") throw new PdmException("Check in a working version before releasing.");
                    var form = new InputForm("Release " + VaultPaths.FileName(node.Path));
                    var comment = form.Text("What is this release for?");
                    if (!form.Show("Make shop package")) return;
                    if (string.IsNullOrWhiteSpace(comment.Text)) throw new PdmException("Enter a release comment.");
                    var drawings = await vault.Portal.GetAsync<List<string>>("/files/" + id + "/release-drawings", default) ?? new List<string>();
                    var paths = new[] { node.Path }.Concat(drawings).ToList();
                    await RequireCheckout(vault, paths);
                    var rules = VaultRules.Load(vault.Root);
                    var number = detail.File.Number;
                    var tags = await vault.Git.CheckAsync(vault.Root, new[] { "ls-remote", "--tags", "origin", "refs/tags/release/" + number + "/*" });
                    var used = new HashSet<string>(tags.Out.Split('\n').Select(line => line.Trim().Split('/').Last()));
                    var revision = rules.Revisions.First;
                    while (used.Contains(revision)) revision = rules.Revisions.Next(revision);
                    var full = vault.CheckedCadPath(node.Path);
                    var info = _app.Host.Describe(full) ?? throw new PdmException("Could not read the data card.");
                    info.Properties.TryGetValue("Revision", out var priorRevision);
                    info.Properties.TryGetValue("State", out var priorState);
                    info.Properties["Revision"] = revision;
                    info.Properties["State"] = "Released";
                    var configs = info.Configurations.Select(c => new KeyValuePair<string, IDictionary<string,string>>(c.Name, c.Properties)).ToList();
                    var missing = DataCard.Check(rules, node.Path, info.Properties, configs, true);
                    if (missing.Count > 0)
                    {
                        if (Ask.Show("Fill in the data card to release", string.Join("\n", missing), "Open data card", "Close"))
                            _app.Host.EditCard(full, node.Path, rules, _app.Host.Describe(full), _app.Me);
                        return;
                    }
                    job = new Package { Comment = comment.Text.Trim(), FileId = id, Revision = revision,
                        Folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName,
                        Locks = (await vault.LocksAsync(default)).Where(l => paths.Contains(l.Path, StringComparer.OrdinalIgnoreCase) &&
                            l.Owner.Equals(vault.Me, StringComparison.OrdinalIgnoreCase)).ToDictionary(l => l.Path, l => l.Id),
                        DrawingOids = new Dictionary<string, string>() };
                    var released = new Dictionary<string,string> { ["Revision"] = revision, ["State"] = "Released" };
                    before[full] = new Dictionary<string,string> { ["Revision"] = priorRevision, ["State"] = priorState };
                    _app.Host.WriteProperties(full, released);
                    _app.Host.ExportShop(full, job.Folder, number + " " + revision, info);
                    if (VaultPaths.Kind(node.Path) != "drawing")
                    {
                        var parents = await vault.Portal.ReferencesAsync(id, false, default);
                        var drawingIndex = 0;
                        foreach (var path in parents.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => VaultPaths.Kind(p) == "drawing"))
                        {
                            var name = number + " " + revision + " Drawing " + (++drawingIndex);
                            if (drawings.Contains(path, StringComparer.OrdinalIgnoreCase))
                            {
                                var drawingPath = vault.CheckedCadPath(path);
                                var card = _app.Host.Describe(drawingPath) ?? throw new PdmException("Could not open " + path + ".");
                                card.Properties.TryGetValue("Revision", out var drawingRevision);
                                card.Properties.TryGetValue("State", out var drawingState);
                                before[drawingPath] = new Dictionary<string, string> { ["Revision"] = drawingRevision, ["State"] = drawingState };
                                _app.Host.WriteProperties(drawingPath, released);
                                _app.Host.ExportShop(drawingPath, job.Folder, name, card);
                                continue;
                            }
                            var drawing = await vault.Portal.FileByPathAsync(path, default);
                            if (drawing?.Latest == null) throw new PdmException("The drawing has no saved version: " + path);
                            var snapshot = await vault.SnapshotAsync(drawing.Latest.Commit, path, default);
                            _app.Host.ExportSavedDrawing(snapshot, path, vault.Root, node.Path, job.Folder, name);
                        }
                    }
                    var result = await vault.CheckInAsync(new CheckInRequest { Files = paths,
                        KeepCheckedOut = true, Release = true, Comment = job.Comment, LocalVersionSaved = async sha =>
                        {
                            job.Commit = sha;
                            job.Oid = await vault.LfsOidAtHeadAsync(node.Path, default).ConfigureAwait(false);
                            foreach (var drawing in drawings)
                                job.DrawingOids.Add(drawing, await vault.LfsOidAtHeadAsync(drawing, default).ConfigureAwait(false));
                            File.WriteAllText(pending + ".tmp", JsonSerializer.Serialize(job));
                            File.Move(pending + ".tmp", pending);
                        } }, null, default);
                    if (File.Exists(pending)) before.Clear();
                    if (!result.Ok || result.Queued) throw new PdmException(string.Join("\n", result.Problems) + " Connect and finish check in before releasing.");
                }
                if (OfflineQueue.Load(vault.Root).Entries.Any(e => e.Files.Contains(node.Path)))
                {
                    var sent = await vault.SendQueuedAsync(null, default);
                    if (!sent.Ok || sent.Queued) throw new PdmException("Finish the waiting check in, then choose Release again.");
                }
                await vault.Git.CheckAsync(vault.Root, new[] { "fetch", "origin", vault.Settings.Branch });
                if (!(await vault.Git.RunAsync(vault.Root, new[] { "merge-base", "--is-ancestor", job.Commit, vault.Origin })).Ok)
                {
                    var latest = (await vault.Git.CheckAsync(vault.Root, new[] { "log", "-1", "--format=%H", vault.Origin, "--", node.Path })).Out.Trim();
                    var blob = await vault.Git.RunAsync(vault.Root, new[] { "show", latest + ":" + node.Path });
                    if (!blob.Ok || job.Oid == null || !blob.Out.Split('\n').Any(l => l.Trim() == "oid sha256:" + job.Oid))
                        throw new PdmException("The saved shop package does not match the version on the server. Check the pending release in the runbook.");
                    foreach (var drawing in job.DrawingOids ?? new Dictionary<string, string>())
                    {
                        var pointer = await vault.Git.RunAsync(vault.Root, new[] { "show", latest + ":" + drawing.Key });
                        if (!pointer.Ok || drawing.Value == null || !pointer.Out.Split('\n').Any(l => l.Trim() == "oid sha256:" + drawing.Value))
                            throw new PdmException("The saved shop package no longer matches " + drawing.Key + ".");
                    }
                    job.Commit = latest;
                }
                var releases = await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + id + "/releases", default);
                var existing = releases?.FirstOrDefault(r => r.Commit == job.Commit && r.Revision == job.Revision);
                if (existing == null && !string.IsNullOrWhiteSpace((await vault.Git.CheckAsync(vault.Root, new[] { "ls-remote", "--tags", "origin",
                    "refs/tags/release/" + node.Status.Number + "/" + job.Revision })).Out))
                {
                    File.Move(pending, pending + "." + Guid.NewGuid().ToString("N") + ".superseded");
                    throw new PdmException("Another release used this revision. Choose Release again to make a package with the next letter.");
                }
                var release = existing ??
                    await vault.Portal.PostAsync<ReleaseInfo>("/files/" + id + "/release", new { commit = job.Commit, comment = job.Comment,
                        expectedRevision = job.Revision }, default);
                if (release.Revision != job.Revision) throw new PdmException("The portal revision differs from the package. Tell an admin.");
                foreach (var file in Directory.GetFiles(job.Folder)) await vault.Portal.UploadShopAsync(release.Id, file, default);
                var locks = await vault.LocksAsync(default);
                var unlocked = true;
                foreach (var entry in job.Locks ?? new Dictionary<string, string> { [node.Path] = job.LockId })
                {
                    var held = locks.FirstOrDefault(l => l.Path.Equals(entry.Key, StringComparison.OrdinalIgnoreCase));
                    if (held != null && held.Id == entry.Value && !(await vault.Git.RunAsync(vault.Root, new[] { "lfs", "unlock", "--id=" + held.Id })).Ok)
                        unlocked = false;
                    else if (held == null || held.Id == entry.Value)
                        vault.FixReadOnly(new[] { entry.Key }, new List<string>());
                }
                _app.Show(unlocked ? MessageKind.Success : MessageKind.Warning, "Released at " + release.Revision + "." +
                    (unlocked ? "" : " Check the file lock in the portal."));
                File.Delete(pending);
                _app.SoonRefresh(true);
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                foreach (var entry in before)
                {
                    try { _app.Host.WriteProperties(entry.Key, entry.Value); }
                    catch (Exception restore) { message += "\nCheck Revision and State: " + restore.Message; }
                }
                _app.Show(MessageKind.Error, message);
            }
            finally { _publishing = false; _app.Host.Finish(); }
        }
    }
}

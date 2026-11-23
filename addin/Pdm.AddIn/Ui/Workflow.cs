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
            public string Comment { get; set; }
            public string Folder { get; set; }
            public long FileId { get; set; }
        }

        private async Task Revise(Node node, long id)
        {
            try
            {
                var form = new InputForm("Revise " + VaultPaths.FileName(node.Path));
                var reason = form.Text("Why does it need a change?");
                if (!form.Show("Revise")) return;
                if (string.IsNullOrWhiteSpace(reason.Text)) throw new PdmException("Enter a reason to revise.");
                var vault = _app.Vault;
                await vault.Portal.PostAsync<FileSummary>("/files/" + id + "/revise", new { reason = reason.Text.Trim() }, default);
                await RequireCheckout(vault, new[] { node.Path });
                try { _app.Host.WriteProperties(vault.Full(node.Path), new Dictionary<string, string> { ["State"] = "Work in progress" }); }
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
        private async Task Release(Node node, long id)
        {
            if (_publishing || _app.Busy) return;
            _publishing = true;
            string editedPath = null;
            Dictionary<string,string> before = null;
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
                    await RequireCheckout(vault, new[] { node.Path });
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
                    if (missing.Count > 0) throw new PdmException(string.Join("\n", missing));
                    job = new Package { Comment = comment.Text.Trim(), FileId = id, Revision = revision,
                        Folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName };
                    before = new Dictionary<string,string> { ["Revision"] = priorRevision, ["State"] = priorState };
                    editedPath = full;
                    _app.Host.WriteProperties(full, new Dictionary<string,string> { ["Revision"] = revision, ["State"] = "Released" });
                    _app.Host.ExportShop(full, job.Folder, number + " " + revision, info);
                    if (VaultPaths.Kind(node.Path) != "drawing")
                    {
                        var parents = await vault.Portal.ReferencesAsync(id, false, default);
                        var drawingIndex = 0;
                        foreach (var path in parents.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => VaultPaths.Kind(p) == "drawing"))
                        {
                            var drawing = vault.CheckedCadPath(path);
                            var state = (await vault.StatusAsync(true, default)).Get(path);
                            if (state == null || state.Modified || state.OutOfDate || state.DeletedOnServer || _app.Host.UnsavedAmong(new[] { drawing }).Count > 0)
                                throw new PdmException("Check in or get the latest drawing before releasing " + path + ".");
                            if (VaultPaths.IsLfsPointer(drawing)) await vault.DownloadAsync(new[] { path }, null, default);
                            _app.Host.ExportShop(drawing, job.Folder, number + " " + revision + " Drawing " + (++drawingIndex), null);
                        }
                    }
                    editedPath = null;
                    var result = await vault.CheckInAsync(new CheckInRequest { Files = new List<string> { node.Path },
                        KeepCheckedOut = true, Release = true, Comment = job.Comment }, null, default);
                    if (!result.Ok || result.Queued) throw new PdmException(string.Join("\n", result.Problems) + " Connect and finish check in before releasing.");
                    job.Commit = (await vault.Git.CheckAsync(vault.Root, new[] { "log", "-1", "--format=%H", "HEAD", "--", node.Path })).Out.Trim();
                    File.WriteAllText(pending + ".tmp", JsonSerializer.Serialize(job));
                    File.Move(pending + ".tmp", pending);
                }
                var releases = await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + id + "/releases", default);
                var release = releases?.FirstOrDefault(r => r.Commit == job.Commit && r.Revision == job.Revision) ??
                    await vault.Portal.PostAsync<ReleaseInfo>("/files/" + id + "/release", new { commit = job.Commit, comment = job.Comment,
                        expectedRevision = job.Revision }, default);
                if (release.Revision != job.Revision) throw new PdmException("The portal revision differs from the package. Tell an admin.");
                foreach (var file in Directory.GetFiles(job.Folder)) await vault.Portal.UploadShopAsync(release.Id, file, default);
                var unlock = await vault.Git.RunAsync(vault.Root, new[] { "lfs", "unlock", node.Path });
                _app.Show(unlock.Ok ? MessageKind.Success : MessageKind.Warning, "Released at " + release.Revision + "." +
                    (unlock.Ok ? "" : " Check the file lock in the portal."));
                File.Delete(pending);
                _app.SoonRefresh(true);
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                if (editedPath != null)
                {
                    try { _app.Host.WriteProperties(editedPath, before); }
                    catch (Exception restore) { message += "\nCheck Revision and State: " + restore.Message; }
                }
                _app.Show(MessageKind.Error, message);
            }
            finally { _publishing = false; _app.Host.Finish(); }
        }
    }
}

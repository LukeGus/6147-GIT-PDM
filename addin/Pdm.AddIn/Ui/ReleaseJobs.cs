using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Auth;
using SolidWorks.Interop.sldworks;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed partial class PdmPane
    {
        private sealed class ReleaseJob
        {
            public string Intent { get; set; }
            public string BaseCommit { get; set; }
            public string User { get; set; }
            public string Revision { get; set; }
            public string Commit { get; set; }
            public string Oid { get; set; }
            public string LockId { get; set; } // Existing jobs saved before drawing locks were tracked.
            public Dictionary<string, string> Locks { get; set; }
            public Dictionary<string, string> DrawingOids { get; set; }
            public Dictionary<string, string> MetaBlobs { get; set; }
            public Dictionary<string, Dictionary<string, string>> PriorProperties { get; set; }
            public Dictionary<string, string> SavedDrawings { get; set; }
            public string Comment { get; set; }
            public string Folder { get; set; }
            public long FileId { get; set; }
            public long ReleaseId { get; set; }
            public string Path { get; set; }
            public string Number { get; set; }
            public Dictionary<string, string> Exports { get; set; }
            public DateTimeOffset RetryAfter { get; set; }
            public bool NeedsExportRetry { get; set; }
        }

        private readonly CadExportWorker _cadWorker = new CadExportWorker();
        private readonly CancellationTokenSource _cadLifetime = new CancellationTokenSource();
        private bool _publishing;
        private bool _cadBackground;
        private OpProgress _releaseProgress;

        private static string JobRoot(Vault vault) => Path.Combine(vault.DataDir, "shop");
        private static string JobFile(Vault vault, long id) => Path.Combine(JobRoot(vault), id + ".json");
        private static string PackageFile(Vault vault, long fileId, long releaseId) =>
            Path.Combine(JobRoot(vault), fileId + "-" + releaseId + ".json");

        private static string PromoteJob(Vault vault, string pending, ReleaseJob job)
        {
            var package = PackageFile(vault, job.FileId, job.ReleaseId);
            if (pending != package) File.Move(pending, package);
            return package;
        }

        private static string PendingPackage(Vault vault, long fileId) =>
            Directory.Exists(JobRoot(vault))
                ? Directory.EnumerateFiles(JobRoot(vault), fileId + "-*.json").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;

        private static void SaveJob(string file, ReleaseJob job)
        {
            var temporary = file + ".tmp";
            // Use the serializer defaults here to read the existing release journal files as well.
            File.WriteAllText(temporary, System.Text.Json.JsonSerializer.Serialize(job));
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
        }

        private static ReleaseJob ReadJob(string file) =>
            System.Text.Json.JsonSerializer.Deserialize<ReleaseJob>(File.ReadAllText(file))
            ?? throw new PdmException("The saved release job could not be read.");

        private void ReleaseStage(string text)
        {
            if (text != null) Log.Info(text);
            _releaseProgress = text == null ? null : new OpProgress(text);
            RenderMain();
        }

        internal async Task Release(Node node, long id)
        {
            if (_publishing || _app.Busy) return;
            _publishing = true;
            var vault = _app.Vault;
            var pending = JobFile(vault, id);
            var ct = _cadLifetime.Token;
            var start = Stopwatch.StartNew();
            try
            {
                Directory.CreateDirectory(JobRoot(vault));
                ReleaseJob job;
                if (File.Exists(pending))
                {
                    job = ReadJob(pending);
                    job.Path = job.Path ?? node.Path;
                    job.Number = job.Number ?? node.Status?.Number;
                    SaveJob(pending, job);
                }
                else
                {
                    job = await PrepareRelease(vault, node.Path, id, pending, ct);
                    if (job == null) return;
                }
                if (!Owns(vault, job)) throw new PdmException("Sign in as the person who started this release.");
                if (job.ReleaseId == 0) await SubmitRelease(vault, pending, job, ct);
                job.NeedsExportRetry = false;
                job.RetryAfter = DateTimeOffset.MinValue;
                SaveJob(pending, job);
                PromoteJob(vault, pending, job);
                _app.Show(MessageKind.Success, "Released at " + job.Revision + ". Manufacturing files will be prepared in the background.");
                _app.SoonRefresh(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error("Release " + node.Path, ex);
                if (_app.Vault == vault) _app.Show(MessageKind.Error, ex.Message,
                    File.Exists(pending) ? "Resume release" : null, () => _ = RunPaneAction(() => Release(node, id)));
            }
            finally
            {
                _publishing = false;
                try { _app.Host.Finish(); } catch (Exception ex) { Log.Error("Close release documents", ex); }
                ReleaseStage(null);
                Log.Info("Release command finished in " + start.Elapsed.TotalSeconds.ToString("0.0") + " s");
            }
            if (_app.Vault == vault && !_cadBackground) _ = BackgroundCadWork(allowPaneAction: true);
        }

        private static bool Owns(Vault vault, ReleaseJob job) =>
            job.User == null || string.Equals(job.User, vault.Me, StringComparison.OrdinalIgnoreCase);

        private async Task<ReleaseJob> PrepareRelease(Vault vault, string path, long id, string pending, CancellationToken ct)
        {
            ReleaseStage("Checking release requirements");
            var detail = await vault.Portal.FileByPathAsync(path, ct);
            if (detail?.File?.Id != id || detail.File.State == "Revising" || string.IsNullOrWhiteSpace(detail.File.Number))
                throw new PdmException("Check in a numbered working version before releasing.");
            var drawingPaths = await vault.Portal.GetAsync<List<string>>("/files/" + id + "/release-drawings", ct) ?? new List<string>();
            var latest = (await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + id + "/releases", ct))?.FirstOrDefault();
            if (latest != null && detail.File.State == "Released" && detail.Latest?.Commit == latest.Commit)
            {
                var changed = false;
                foreach (var drawing in drawingPaths)
                    changed |= (await vault.Portal.FileByPathAsync(drawing, ct))?.Latest?.Commit != latest.Commit;
                if (!changed) throw new PdmException("Nothing changed since rev " + latest.Revision + ". Check in your changes, then release again.");
            }
            var form = new InputForm("Release " + VaultPaths.FileName(path));
            var comment = form.Text("What is this release for?");
            if (!form.Show("Release", () => string.IsNullOrWhiteSpace(comment.Text) ? "Enter a release comment." : null)) return null;

            var paths = new[] { path }.Concat(drawingPaths).ToList();
            var rules = VaultRules.Load(vault.Root);
            var revision = latest == null ? rules.Revisions.First : rules.Revisions.Next(latest.Revision);
            var initialLocks = await vault.LocksAsync(ct);
            var committed = false;
            try
            {
                ReleaseStage("Checking out the model and its drawings");
                await RequireCheckout(vault, paths);
                var job = new ReleaseJob
                {
                    Intent = Guid.NewGuid().ToString("N"), User = vault.Me, Comment = comment.Text.Trim(), FileId = id,
                    BaseCommit = (await vault.Git.CheckAsync(vault.Root, new[] { "rev-parse", "HEAD" }, ct)).Out.Trim(),
                    Path = path, Number = detail.File.Number, Revision = revision,
                    PriorProperties = new Dictionary<string, Dictionary<string, string>>(),
                    DrawingOids = drawingPaths.ToDictionary(p => p, _ => (string)null),
                    SavedDrawings = new Dictionary<string, string>(),
                    Locks = (await vault.LocksAsync(ct)).Where(l => paths.Contains(l.Path, StringComparer.OrdinalIgnoreCase) &&
                        l.Owner.Equals(vault.Me, StringComparison.OrdinalIgnoreCase)).ToDictionary(l => l.Path, l => l.Id)
                };
                foreach (var member in paths)
                {
                    var full = vault.CheckedCadPath(member);
                    while (true)
                    {
                        var card = _app.Host.ReadCardProperties(full) ?? throw new PdmException("Could not read the data card for " + member + ".");
                        var properties = new Dictionary<string, string>(card.Properties, StringComparer.OrdinalIgnoreCase);
                        foreach (var fill in DataCard.Fill(rules, member, properties, _app.Me)) properties[fill.Key] = fill.Value;
                        properties["Revision"] = revision;
                        properties["State"] = "Released";
                        var configs = card.Configurations.Select(c =>
                            new KeyValuePair<string, IDictionary<string, string>>(c.Name, c.Properties)).ToList();
                        var missing = DataCard.Check(rules, member, properties, configs, true);
                        if (missing.Count == 0)
                        {
                            card.Properties.TryGetValue("Revision", out var priorRevision);
                            card.Properties.TryGetValue("State", out var priorState);
                            job.PriorProperties[member] = new Dictionary<string, string> { ["Revision"] = priorRevision, ["State"] = priorState };
                            break;
                        }
                        if (!Ask.Show("Fill in the data card to release " + VaultPaths.FileName(member), string.Join("\n", missing),
                            "Open data card", "Cancel release") || !_app.Host.EditCard(full, member, rules, _app.Host.Describe(full) ?? card, _app.Me))
                            return null;
                    }
                }

                if (VaultPaths.Kind(path) != "drawing")
                {
                    var references = await vault.Portal.ReferencesAsync(id, false, ct);
                    foreach (var drawing in references.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(p => VaultPaths.Kind(p) == "drawing" && !drawingPaths.Contains(p, StringComparer.OrdinalIgnoreCase)))
                    {
                        var saved = await vault.Portal.FileByPathAsync(drawing, ct);
                        if (saved?.Latest != null) job.SavedDrawings.Add(drawing, saved.Latest.Commit);
                    }
                }
                job.Folder = Directory.CreateDirectory(Path.Combine(JobRoot(vault), job.Intent)).FullName;
                SaveJob(pending, job);
                committed = true;
                return job;
            }
            finally
            {
                if (!committed)
                {
                    try
                    {
                        var status = await vault.StatusAsync(false, ct);
                        var locks = await vault.LocksAsync(ct);
                        var clean = locks.Where(l => l.Owner.Equals(vault.Me, StringComparison.OrdinalIgnoreCase) &&
                            paths.Contains(l.Path, StringComparer.OrdinalIgnoreCase) && !initialLocks.Any(old => old.Id == l.Id) &&
                            status.Get(l.Path) is FileStatus state && !state.Modified &&
                            _app.Host.UnsavedAmong(new[] { vault.Full(l.Path) }).Count == 0)
                            .ToDictionary(l => l.Path, l => l.Id);
                        await ClearReleaseLocks(vault, clean, ct);
                    }
                    catch (Exception ex) { Log.Error("Release canceled: clear new clean checkouts", ex); }
                    _app.SoonRefresh(true);
                }
            }
        }

        private async Task SubmitRelease(Vault vault, string pending, ReleaseJob job, CancellationToken ct)
        {
            var paths = new[] { job.Path }.Concat((job.DrawingOids ?? new Dictionary<string, string>()).Keys).ToList();
            if (string.IsNullOrEmpty(job.Commit))
            {
                // Recover a commit created just before SOLIDWORKS or Windows stopped.
                var saved = await FindReleaseCommit(vault, "HEAD", job, ct);
                if (saved != null)
                {
                    await SaveVersion(vault, pending, job, saved, ct);
                    await vault.Exclusive(() =>
                    {
                        var queue = OfflineQueue.Load(vault.Root);
                        if (!queue.Entries.Any(e => e.Commit == saved))
                        {
                            queue.Entries.Add(new OfflineQueue.Entry
                            {
                                Commit = saved, Files = paths, Comment = job.Comment, Keep = true,
                                ExpectedLocks = job.Locks, PushOptions = new List<string> { "pdm-release" }, At = DateTimeOffset.UtcNow
                            });
                            queue.Save(vault.Root);
                        }
                        return Task.FromResult(true);
                    }, ct);
                }
                else
                {
                    var actual = await vault.LocksAsync(ct);
                    if (job.Locks == null || job.Locks.Any(l => !actual.Any(a => a.Path.Equals(l.Key, StringComparison.OrdinalIgnoreCase) &&
                        a.Id == l.Value && a.Owner.Equals(vault.Me, StringComparison.OrdinalIgnoreCase))))
                        throw new PdmException("A release checkout changed. Check the file locks before resuming this release.");
                    try
                    {
                        var properties = new Dictionary<string, string> { ["Revision"] = job.Revision, ["State"] = "Released" };
                        foreach (var path in paths) _app.Host.WriteProperties(vault.CheckedCadPath(path), properties);
                        var result = await vault.CheckInAsync(new CheckInRequest
                        {
                            Files = paths, KeepCheckedOut = true, Release = true, ReleaseIntent = job.Intent, Comment = job.Comment,
                            LocalVersionSaved = sha => SaveVersion(vault, pending, job, sha, ct)
                        }, new Progress<OpProgress>(p => ReleaseStage(p.Text)), ct);
                        CheckSubmission(result);
                    }
                    catch
                    {
                        if (string.IsNullOrEmpty(job.Commit) && await FindReleaseCommit(vault, "HEAD", job, ct) == null)
                            foreach (var prior in job.PriorProperties)
                                _app.Host.WriteProperties(vault.CheckedCadPath(prior.Key), prior.Value);
                        throw;
                    }
                }
            }

            if (OfflineQueue.Load(vault.Root).Entries.Any(e => e.Files.Any(p => p.Equals(job.Path, StringComparison.OrdinalIgnoreCase))))
            {
                ReleaseStage("Uploading the saved CAD check-in");
                var sent = await vault.SendQueuedAsync(new Progress<OpProgress>(p => ReleaseStage(p.Text)), ct);
                CheckSubmission(sent);
            }

            ReleaseStage("Verifying the saved CAD check-in");
            var ancestor = await vault.Git.RunAsync(vault.Root, new[] { "merge-base", "--is-ancestor", job.Commit, vault.Origin }, ct);
            if (!ancestor.Ok)
            {
                await vault.Git.CheckAsync(vault.Root, new[] { "fetch", "origin", vault.Settings.Branch }, ct);
                ancestor = await vault.Git.RunAsync(vault.Root, new[] { "merge-base", "--is-ancestor", job.Commit, vault.Origin }, ct);
            }
            if (!ancestor.Ok)
            {
                var rebased = await FindReleaseCommit(vault, vault.Origin, job, ct);
                if (rebased == null && job.Intent == null)
                    rebased = (await vault.Git.CheckAsync(vault.Root, new[] { "log", "-1", "--format=%H", vault.Origin, "--", job.Path }, ct)).Out.Trim();
                if (string.IsNullOrEmpty(rebased) || job.Oid == null || job.Oid != await vault.LfsOidAtAsync(rebased, job.Path, ct))
                    throw new PdmException("The saved release does not match the CAD check-in on the server.");
                foreach (var drawing in job.DrawingOids ?? new Dictionary<string, string>())
                    if (drawing.Value == null || drawing.Value != await vault.LfsOidAtAsync(rebased, drawing.Key, ct))
                        throw new PdmException("The saved release no longer matches " + drawing.Key + ".");
                foreach (var meta in job.MetaBlobs ?? new Dictionary<string, string>())
                    if (meta.Value != await MetaBlob(vault, rebased, meta.Key, ct))
                        throw new PdmException("The saved release data card no longer matches " + meta.Key + ".");
                job.Commit = rebased;
                SaveJob(pending, job);
            }

            ReleaseStage("Waiting for the portal to record the revision");
            var release = await vault.Portal.PostAsync<ReleaseInfo>("/files/" + job.FileId + "/release",
                new { commit = job.Commit, comment = job.Comment, expectedRevision = job.Revision, exportPending = true }, ct);
            job.ReleaseId = release.Id;
            job.Number = release.Number;
            if (job.Locks == null)
                job.Locks = job.LockId == null ? new Dictionary<string, string>() : new Dictionary<string, string> { [job.Path] = job.LockId };
            SaveJob(pending, job);
            await FinishReleaseCheckouts(vault, pending, job, ct);
            _app.SoonRefresh(true);
        }

        private static void CheckSubmission(ActionResult result)
        {
            if (result.Queued) throw new PdmException("CAD is saved locally. The release will resume when the vault reconnects.");
            if (!result.Ok) throw new PdmException(result.Message ?? string.Join("\n", result.Problems.Concat(result.Unsaved)));
        }

        private static async Task<string> FindReleaseCommit(Vault vault, string reference, ReleaseJob job, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(job.Intent)) return null;
            var range = job.BaseCommit == null ? reference : job.BaseCommit + ".." + reference;
            var sha = (await vault.Git.CheckAsync(vault.Root, new[] { "log", "-1", "--format=%H", "--fixed-strings",
                "--grep=Pdm-Release-Intent: " + job.Intent, range }, ct)).Out.Trim();
            return sha.Length == 0 ? null : sha;
        }

        private static async Task<string> MetaBlob(Vault vault, string sha, string path, CancellationToken ct) =>
            (await vault.Git.CheckAsync(vault.Root, new[] { "rev-parse", sha + ":" + VaultPaths.MetaFor(path) }, ct)).Out.Trim();

        private static async Task SaveVersion(Vault vault, string pending, ReleaseJob job, string sha, CancellationToken ct)
        {
            job.Oid = await vault.LfsOidAtAsync(sha, job.Path, ct);
            foreach (var drawing in job.DrawingOids.Keys.ToList())
                job.DrawingOids[drawing] = await vault.LfsOidAtAsync(sha, drawing, ct);
            job.MetaBlobs = new Dictionary<string, string>();
            foreach (var path in job.DrawingOids.Keys.Append(job.Path))
                job.MetaBlobs.Add(path, await MetaBlob(vault, sha, path, ct));
            job.Commit = sha;
            SaveJob(pending, job);
        }

        private static async Task ClearReleaseLocks(Vault vault, Dictionary<string, string> expected, CancellationToken ct)
        {
            if (expected.Count == 0) return;
            var checkedLocks = await vault.Git.CheckAsync(vault.Root, new[] { "lfs", "locks", "--json" }, ct);
            var locks = StatusMerge.ParseLocks(checkedLocks.Out);
            foreach (var pair in expected.ToList())
            {
                ct.ThrowIfCancellationRequested();
                var held = locks.FirstOrDefault(l => l.Path.Equals(pair.Key, StringComparison.OrdinalIgnoreCase));
                if (held != null && held.Id == pair.Value)
                {
                    var unlocked = await vault.Git.RunAsync(vault.Root, new[] { "lfs", "unlock", "--id=" + held.Id }, ct);
                    if (!unlocked.Ok) continue;
                }
                vault.FixReadOnly(new[] { pair.Key }, held != null && held.Id != pair.Value &&
                    held.Owner.Equals(vault.Me, StringComparison.OrdinalIgnoreCase) ? new[] { pair.Key } : Array.Empty<string>());
                expected.Remove(pair.Key);
            }
        }

        internal void StopCadWork() => _cadLifetime.Cancel();

        private async Task ResumeSavedRelease()
        {
            var vault = _app.Vault;
            var ct = _cadLifetime.Token;
            if (vault == null || !vault.Online || _app.Busy || _paneAction || _publishing || ct.IsCancellationRequested) return;
            var root = JobRoot(vault);
            if (!Directory.Exists(root)) return;

            foreach (var file in Directory.EnumerateFiles(root, "*.json")
                .Where(path => long.TryParse(Path.GetFileNameWithoutExtension(path), out _)).OrderBy(File.GetLastWriteTimeUtc))
            {
                ReleaseJob job;
                try { job = ReadJob(file); }
                catch (Exception ex) { Log.Error("Read pending release " + Path.GetFileName(file), ex); continue; }
                if (!Owns(vault, job) || job.RetryAfter > DateTimeOffset.UtcNow) continue;
                if (string.IsNullOrEmpty(job.Commit) && await FindReleaseCommit(vault, "HEAD", job, ct) == null) continue;
                if (_paneAction || _publishing || _app.Busy || vault != _app.Vault) return;
                _paneAction = _publishing = true;
                RenderToolbar();
                try
                {
                    if (job.Path == null)
                        job.Path = (await vault.Portal.GetAsync<FileDetail>("/files/" + job.FileId, ct))?.File?.Path;
                    if (job.Path == null) throw new PdmException("The file for this pending release was not found.");
                    if (job.ReleaseId == 0) await SubmitRelease(vault, file, job, ct);
                    PromoteJob(vault, file, job);
                    _app.Show(MessageKind.Success, "Released at " + job.Revision + ". Manufacturing files are pending.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    job.RetryAfter = DateTimeOffset.UtcNow.AddMinutes(1);
                    SaveJob(file, job);
                    Log.Error("Resume CAD release", ex);
                }
                finally { _publishing = _paneAction = false; ReleaseStage(null); }
                return;
            }
        }

        private async Task BackgroundCadWork(bool allowPaneAction = false)
        {
            var vault = _app.Vault;
            var ct = _cadLifetime.Token;
            if (vault == null || !vault.Online || _app.Busy || _publishing || _cadBackground ||
                (!allowPaneAction && _paneAction) || ct.IsCancellationRequested) return;

            _cadBackground = true;
            try
            {
                var root = JobRoot(vault);
                if (Directory.Exists(root))
                {
                    foreach (var queued in Directory.EnumerateFiles(root, "*.json")
                        .OrderBy(path => Path.GetFileNameWithoutExtension(path).Contains("-")).ThenBy(File.GetLastWriteTimeUtc).ToList())
                    {
                        var file = queued;
                        if (vault != _app.Vault || _app.Busy || ct.IsCancellationRequested) return;
                        ReleaseJob job;
                        try { job = ReadJob(file); }
                        catch (Exception ex) { Log.Error("Read pending release " + Path.GetFileName(file), ex); continue; }
                        if (!Owns(vault, job) || job.RetryAfter > DateTimeOffset.UtcNow || string.IsNullOrEmpty(job.Commit)) continue;
                        if (job.ReleaseId == 0) continue;

                        if (file != PackageFile(vault, job.FileId, job.ReleaseId)) continue;
                        await FinishReleaseCheckouts(vault, file, job, ct);
                        if (job.NeedsExportRetry)
                        {
                            try { await vault.Portal.PackageStatusAsync(job.ReleaseId, null, ct); }
                            catch (Exception ex) when (!(ex is OperationCanceledException)) { Log.Error("Update export status", ex); }
                            continue;
                        }
                        await FinishPackage(vault, file, job, ct);
                        return;
                    }
                }
                await GeneratePreview(vault, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { Log.Error("Process background CAD work", ex); }
            finally { _cadBackground = false; }
        }

        private async Task FinishReleaseCheckouts(Vault vault, string file, ReleaseJob job, CancellationToken ct)
        {
            if (job.Locks == null || job.Locks.Count == 0) return;
            try
            {
                var had = job.Locks.Count;
                await vault.Exclusive(async () =>
                {
                    await ClearReleaseLocks(vault, job.Locks, ct);
                    SaveJob(file, job);
                    return true;
                }, ct);
                if (job.Locks.Count < had)
                {
                    _app.SoonRefresh(true);
                    _ = RefreshReleaseLocks(vault, ct);
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException)) { Log.Error("Clear released file checkouts", ex); }
        }

        private static async Task RefreshReleaseLocks(Vault vault, CancellationToken ct)
        {
            try { await vault.Portal.RefreshLocksAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { Log.Error("Refresh released file checkouts in the portal", ex); }
        }

        private async Task FinishPackage(Vault vault, string pending, ReleaseJob job, CancellationToken ct)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                var release = await vault.Portal.GetAsync<ReleaseInfo>("/releases/" + job.ReleaseId, ct)
                    ?? throw new PdmException("The recorded release could not be found.");
                if (!VaultPaths.IsInside(JobRoot(vault), job.Folder))
                    throw new PdmException("The saved export folder is outside this vault's job directory.");
                if (release.PackageStatus != "Ready")
                {
                    if (job.Exports == null)
                    {
                        job.Exports = await ExportPackage(vault, job, release, ct);
                        SaveJob(pending, job);
                        Log.Info("Generated manufacturing files for " + job.Number + " in " + timer.Elapsed.TotalSeconds.ToString("0.0") + " s");
                    }
                    var uploaded = release.ShopFiles.ToDictionary(f => f.Name, f => f.Sha256, StringComparer.OrdinalIgnoreCase);
                    foreach (var export in job.Exports)
                    {
                        if (vault != _app.Vault) return;
                        if (uploaded.TryGetValue(export.Key, out var sha) && sha == export.Value) continue;
                        var path = Path.Combine(job.Folder, export.Key);
                        var upload = Stopwatch.StartNew();
                        if (!await vault.BackgroundTransferAsync(token => vault.Portal.UploadShopAsync(job.ReleaseId, path, token), ct)) return;
                        Log.Info("Uploaded " + export.Key + " in " + upload.Elapsed.TotalSeconds.ToString("0.0") + " s");
                    }
                    await vault.Portal.PackageStatusAsync(job.ReleaseId, job.Exports, ct);
                }
                if (job.Locks?.Count > 0)
                {
                    job.RetryAfter = DateTimeOffset.UtcNow.AddMinutes(1);
                    SaveJob(pending, job);
                    return;
                }
                File.Delete(pending);
                DeleteJobFolder(JobRoot(vault), job.Folder);
                if (_app.Vault == vault && _shopTab.IsChecked == true) _ = OpenShop();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error("Manufacturing package for " + job.Number, ex);
                job.NeedsExportRetry = !(ex is OfflineException);
                job.RetryAfter = DateTimeOffset.UtcNow.AddMinutes(1);
                SaveJob(pending, job);
                if (job.NeedsExportRetry)
                {
                    try { await vault.Portal.PackageStatusAsync(job.ReleaseId, null, ct); }
                    catch (Exception status) { Log.Error("Report manufacturing export failure", status); }
                    if (_app.Vault == vault)
                    {
                        _app.Show(MessageKind.Warning, "Released at " + job.Revision + ". Manufacturing files need attention. " + ex.Message,
                            "Retry exports", () => RetryPackage(job.FileId, job.ReleaseId));
                        if (_shopTab.IsChecked == true) _ = OpenShop();
                    }
                }
            }
        }

        private async Task<Dictionary<string, string>> ExportPackage(Vault vault, ReleaseJob job, ReleaseInfo release, CancellationToken ct)
        {
            // Older journals already contain the files made before the CAD check-in.
            if (job.Intent == null)
                return await Task.Run(() => HashExports(job.Folder), ct);

            var prefix = job.Number + " " + job.Revision;
            var work = Path.Combine(job.Folder, "work");
            Directory.CreateDirectory(work);
            var drawingSets = release.DrawingPaths.Select(p => new { Path = p, Commit = release.Commit, Related = true })
                .Concat((job.SavedDrawings ?? new Dictionary<string, string>()).Select(p => new { Path = p.Key, Commit = p.Value, Related = false }))
                .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList();

            await ExportMember(vault, work, 0, release.Path, release.Commit, prefix, null, null, ct);
            string model = null;
            try
            {
                if (drawingSets.Any(d => !d.Related))
                    model = await MakeSnapshot(vault, release.Commit, release.Path, ct);
                for (var i = 0; i < drawingSets.Count; i++)
                {
                    var drawing = drawingSets[i];
                    await ExportMember(vault, work, i + 1, drawing.Path, drawing.Commit, prefix + " Drawing " + (i + 1),
                        drawing.Related ? null : model, release.Path, ct);
                }
                return await Task.Run(() =>
                {
                    foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories))
                        File.Copy(file, Path.Combine(job.Folder, Path.GetFileName(file)), true);
                    return HashExports(job.Folder);
                }, ct);
            }
            finally { if (model != null) RemoveSnapshot(model, release.Path); }
        }

        private async Task ExportMember(Vault vault, string root, int index, string path, string commit, string prefix,
            string replaceModel, string modelPath, CancellationToken ct)
        {
            var complete = Path.Combine(root, index.ToString());
            if (Directory.Exists(complete)) return;
            var output = Path.Combine(root, index + ".tmp");
            DeleteJobFolder(root, output);
            Directory.CreateDirectory(output);
            var snapshot = await MakeSnapshot(vault, commit, path, ct);
            try
            {
                if (replaceModel != null)
                {
                    var model = VaultPaths.ToFull(SnapshotRoot(snapshot, path), modelPath);
                    new FileInfo(model).IsReadOnly = false;
                    File.Copy(replaceModel, model, true);
                    new FileInfo(model).IsReadOnly = true;
                }
                await _cadWorker.Run(_app.Host.Executable, snapshot, path, vault.Root, (viewer, host) =>
                {
                    if (VaultPaths.Kind(path) == "drawing" && viewer.ActiveDoc is ModelDoc2 drawing)
                        drawing.ForceRebuild3(false);
                    var card = VaultPaths.Kind(path) == "drawing" ? null : host.ReadCardProperties(snapshot);
                    if (card == null && VaultPaths.Kind(path) != "drawing") throw new PdmException("Could not read the released configuration data.");
                    host.ExportShop(snapshot, output, prefix, card,
                        (configuration, hasFace) => CadExportWorker.SelectFace(viewer, configuration, hasFace));
                    return true;
                }, ct);
                Directory.Move(output, complete);
            }
            finally { RemoveSnapshot(snapshot, path); }
        }

        private static Dictionary<string, string> HashExports(string root)
        {
            var exports = Directory.GetFiles(root).ToDictionary(Path.GetFileName, PreviewQueue.LfsOid, StringComparer.OrdinalIgnoreCase);
            if (exports.Count == 0) throw new PdmException("SOLIDWORKS did not produce any manufacturing files.");
            return exports;
        }

        private async Task GeneratePreview(Vault vault, CancellationToken ct)
        {
            var queue = new PreviewQueue(vault.DataDir);
            var item = queue.Pending().FirstOrDefault(p => p.Commit != null && p.RetryAfter <= DateTimeOffset.UtcNow);
            if (item == null) return;
            if (item.Since < DateTimeOffset.UtcNow.AddDays(-1)) { queue.SkipGeneration(item); return; }
            try
            {
                var file = vault.CheckedCadPath(item.Path);
                if (!File.Exists(file) || VaultPaths.IsLfsPointer(file) ||
                    _app.Host.UnsavedAmong(new[] { file }).Count > 0 ||
                    await Task.Run(() => PreviewQueue.LfsOid(file), ct) != item.Oid ||
                    vault != _app.Vault || _app.Busy || _app.Host.UnsavedAmong(new[] { file }).Count > 0)
                {
                    queue.RetryLater(item);
                    return;
                }
                var previews = _app.Host.MakePreviews(file, queue.Folder, saveViewChanges: false);
                if (previews == null) queue.RetryLater(item);
                else
                {
                    try { queue.Add(item.Oid, item.Path, previews); }
                    finally
                    {
                        if (previews.Png != null) File.Delete(previews.Png);
                        if (previews.Glb != null) File.Delete(previews.Glb);
                    }
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Log.Error("Generate preview for " + item.Path, ex);
                queue.RetryLater(item);
            }
            finally { _app.Host.Finish(); }
        }

        private static Task<string> MakeSnapshot(Vault vault, string commit, string path, CancellationToken ct) =>
            Task.Run(() => vault.SnapshotAsync(commit, path, ct), ct);

        private static string SnapshotRoot(string snapshot, string path) =>
            snapshot.Substring(0, snapshot.Length - path.Length).TrimEnd(Path.DirectorySeparatorChar);

        private static void RemoveSnapshot(string snapshot, string path) =>
            DeleteJobFolder(Path.Combine(Path.GetTempPath(), "6147 PDM", "history"), SnapshotRoot(snapshot, path));

        private static void DeleteJobFolder(string parent, string folder)
        {
            if (!VaultPaths.IsInside(parent, folder) || !Directory.Exists(folder)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    new FileInfo(file).IsReadOnly = false;
                Directory.Delete(folder, true);
            }
            catch (Exception ex) { Log.Error("Clean up CAD job folder", ex); }
        }

        internal void RetryPackage(long fileId, long? releaseId = null)
        {
            var vault = _app.Vault;
            if (vault == null) return;
            var file = releaseId.HasValue ? PackageFile(vault, fileId, releaseId.Value) : PendingPackage(vault, fileId);
            if (file == null || !File.Exists(file))
            {
                _app.Show(MessageKind.Warning, "Open Done on the PC that started this release to retry its exports.");
                return;
            }
            try
            {
                var job = ReadJob(file);
                if (!Owns(vault, job)) throw new PdmException("Sign in as the person who started this release.");
                if (!job.NeedsExportRetry && _cadBackground)
                {
                    _app.Show(MessageKind.Info, "Manufacturing files are queued.");
                    return;
                }
                job.NeedsExportRetry = false;
                job.RetryAfter = DateTimeOffset.MinValue;
                SaveJob(file, job);
                _app.Show(MessageKind.Info, "Manufacturing exports queued.");
                _ = BackgroundCadWork();
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }
    }
}

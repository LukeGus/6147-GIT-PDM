using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core.Git;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed class ActionResult
    {
        public List<string> Done { get; } = new List<string>();
        public List<string> Problems { get; } = new List<string>();
        public List<string> Notes { get; } = new List<string>();
        // Check out: files that need Get latest first.
        public List<string> OutOfDate { get; } = new List<string>();
        // Get latest: open files with unsaved changes that stopped it.
        public List<string> Unsaved { get; } = new List<string>();
        public bool Queued { get; set; }
        public string Commit { get; set; }
        public string Message { get; set; }
        public bool Ok => Problems.Count == 0 && OutOfDate.Count == 0 && Unsaved.Count == 0;
    }

    public sealed class CheckInRequest
    {
        public List<string> Files { get; set; } = new List<string>();
        public string Comment { get; set; } = "";
        public bool KeepCheckedOut { get; set; }
        public bool Release { get; set; }
        public string ReleaseIntent { get; set; }
        public string MovedFrom { get; set; }
        public string MovedTo { get; set; }
        public Func<string, Task> LocalVersionSaved { get; set; }
    }

    public static class TimeWords
    {
        public static string Since(DateTimeOffset when, DateTimeOffset? now = null)
        {
            var n = (now ?? DateTimeOffset.Now).ToLocalTime();
            var w = when.ToLocalTime();
            if (w.Date == n.Date) return "since " + w.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
            if (w.Date == n.Date.AddDays(-1)) return "since yesterday";
            if (w > n.AddDays(-6)) return "since " + w.DayOfWeek;
            return "since " + w.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public sealed partial class Vault
    {
        public async Task<bool> HasIncomingAsync(CancellationToken ct) =>
            await HasRef(Origin, ct).ConfigureAwait(false) && (await IncomingAsync(ct).ConfigureAwait(false)).Count > 0;

        private async Task<List<string>> IncomingAsync(CancellationToken ct)
        {
            var r = await GCheck(ct, "diff", "--name-only", "-z", "--no-renames", "HEAD.." + Origin).ConfigureAwait(false);
            return r.Out.Split('\0').Where(s => s.Length > 0).ToList();
        }

        private async Task<int> AheadAsync(CancellationToken ct)
        {
            if (!await HasRef(Origin, ct).ConfigureAwait(false)) return 0;
            var r = await GCheck(ct, "rev-list", "--count", Origin + "..HEAD").ConfigureAwait(false);
            return int.TryParse(r.Out.Trim(), out var n) ? n : 0;
        }

        private HashSet<string> MineOf(IEnumerable<LockInfo> locks) =>
            new HashSet<string>(locks.Where(l => string.Equals(l.Owner, Me, StringComparison.OrdinalIgnoreCase)).Select(l => l.Path),
                StringComparer.OrdinalIgnoreCase);

        private async Task RefreshPortalLocks()
        {
            if (Portal == null) return;
            try { await Portal.RefreshLocksAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (PdmException ex) { Log.Info("Portal lock refresh: " + ex.Message); }
        }

        // ---------------- Get latest ----------------

        public Task<ActionResult> GetLatestAsync(IProgress<OpProgress> progress, CancellationToken ct, bool automatic = false) => Exclusive(async () =>
        {
            var res = new ActionResult();
            progress?.Report(new OpProgress("Checking the server"));
            if (!await FetchAsync(ct, progress).ConfigureAwait(false)) throw new PdmException(GitException.CouldNotReach);
            if (OfflineQueue.Load(Root).Entries.Count > 0 || await AheadAsync(ct).ConfigureAwait(false) > 0)
            {
                if (automatic) return res;
                var sent = await SendAsync(progress, ct).ConfigureAwait(false);
                res.Problems.AddRange(sent.Problems);
                res.Notes.AddRange(sent.Notes);
                res.Unsaved.AddRange(sent.Unsaved);
                res.Message = sent.Message;
                if (!sent.Ok) return res;
            }
            var exclusions = await VaultSetup.DownloadExclusionsAsync(this, ct).ConfigureAwait(false);
            await VaultSetup.WriteDownloadExclusionsAsync(this, exclusions, ct).ConfigureAwait(false);
            var incoming = await IncomingAsync(ct).ConfigureAwait(false);
            if (automatic && incoming.Count > 0)
            {
                var status = await StatusAsync(false, ct).ConfigureAwait(false);
                if (incoming.Any(path => status.Get(path) is FileStatus file && (file.Modified || file.New || file.LockMine || file.DeletedLocally)))
                    return res;
            }
            var full = incoming.Select(Full).ToList();
            var unsaved = Host.UnsavedAmong(full);
            if (unsaved.Count > 0)
            {
                if (automatic) return res;
                res.Unsaved.AddRange(unsaved);
                res.Message = "Save or close these first, then Get latest again: " + string.Join(", ", unsaved) + ".";
                return res;
            }
            if (incoming.Count > 0) Host.BeforeFilesChange(full);
            try
            {
                if (incoming.Count > 0)
                {
                    progress?.Report(new OpProgress("Updating " + Plural(incoming.Count, "file")));
                    var ahead = await AheadAsync(ct).ConfigureAwait(false);
                    var r = ahead > 0
                        ? await G(ct, "rebase", "--autostash", Origin).ConfigureAwait(false)
                        : await G(ct, "merge", "--ff-only", Origin).ConfigureAwait(false);
                    if (!r.Ok)
                    {
                        if (ahead > 0) await G(ct, "rebase", "--abort").ConfigureAwait(false);
                        var overlap = OverlapFiles(r.Err);
                        throw new PdmException(overlap.Count > 0
                            ? "You changed files that also changed on the server: " + string.Join(", ", overlap.Select(VaultPaths.FileName)) + ". Check them in or undo first."
                            : "Get latest could not update your files. See the log for details.");
                    }
                }
                var pull = await LfsWithProgress(ct, progress, "Downloading", "lfs", "pull").ConfigureAwait(false);
                if (!pull.Ok) throw new GitException(new[] { "lfs" }, pull);
                await UpdateTemplatesAsync(ct).ConfigureAwait(false);
                foreach (var name in new[] { "Templates", "Library", "02 Field and KoP" })
                {
                    if (name.Equals(Settings.TemplatesDir, StringComparison.OrdinalIgnoreCase) ||
                        name.Equals(Settings.LibraryDir, StringComparison.OrdinalIgnoreCase)) continue;
                    var folder = Full(name);
                    try
                    {
                        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    { Log.Info("Empty legacy folder: " + ex.Message); }
                }
            }
            finally
            {
                if (incoming.Count > 0) Host.AfterFilesChange(full.Where(File.Exists));
            }
            FixReadOnly(incoming, MineOf(await LocksAsync(ct).ConfigureAwait(false)));
            res.Done.AddRange(incoming);
            res.Message = incoming.Count == 0 ? "You already have the latest files." : "Updated " + Plural(incoming.Count, "file") + ".";
            return res;
        }, ct);

        private static List<string> OverlapFiles(string err) =>
            (err ?? "").Split('\n').Where(l => l.StartsWith("\t")).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        public static string Plural(int n, string word) => n + " " + word + (n == 1 ? "" : "s");

        // ---------------- Check out ----------------

        public Task<ActionResult> CheckOutAsync(IList<string> paths, IProgress<OpProgress> progress, CancellationToken ct) => Exclusive(async () =>
        {
            var res = new ActionResult();
            progress?.Report(new OpProgress("Checking the server"));
            if (!await FetchAsync(ct).ConfigureAwait(false))
                throw new PdmException("You need the server to check out. " + GitException.CouldNotReach);
            var incoming = new HashSet<string>(await IncomingAsync(ct).ConfigureAwait(false), StringComparer.OrdinalIgnoreCase);
            res.OutOfDate.AddRange(paths.Where(incoming.Contains));
            if (res.OutOfDate.Count > 0)
            {
                res.Message = "There is a newer version on the server. Get latest first, then check out.";
                return res;
            }
            var locks = await LocksAsync(ct).ConfigureAwait(false);
            var tracked = new HashSet<string>((await GCheck(ct, "ls-files", "-z").ConfigureAwait(false)).Out.Split('\0'), StringComparer.OrdinalIgnoreCase);
            var i = 0;
            foreach (var p in paths)
            {
                i++;
                progress?.Report(new OpProgress("Checking out " + i + " of " + Plural(paths.Count, "file"), i, paths.Count));
                var name = VaultPaths.FileName(p);
                if (!IsLockable(p) || !tracked.Contains(p)) { res.Done.Add(p); continue; }
                var held = locks.FirstOrDefault(l => l.Path.Equals(p, StringComparison.OrdinalIgnoreCase));
                if (held != null)
                {
                    if (string.Equals(held.Owner, Me, StringComparison.OrdinalIgnoreCase)) { res.Done.Add(p); MakeWritable(p); continue; }
                    res.Problems.Add(held.Owner + " has " + name + " checked out " + TimeWords.Since(held.LockedAt) + ".");
                    continue;
                }
                if (VaultPaths.IsLfsPointer(Full(p)))
                {
                    var pull = await G(ct, "lfs", "pull", "--include", p, "--exclude", "").ConfigureAwait(false);
                    if (!pull.Ok) { res.Problems.Add("Could not download " + name + "."); continue; }
                }
                var r = await G(ct, "lfs", "lock", "--json", p).ConfigureAwait(false);
                if (!r.Ok)
                {
                    var now = StatusMerge.ParseLocks((await G(ct, "lfs", "locks", "--json", "--path", p).ConfigureAwait(false)).Out).FirstOrDefault();
                    res.Problems.Add(now != null && !string.Equals(now.Owner, Me, StringComparison.OrdinalIgnoreCase)
                        ? now.Owner + " has " + name + " checked out " + TimeWords.Since(now.LockedAt) + "."
                        : "Could not check out " + name + ". " + (new GitException(new[] { "lfs" }, r).Message));
                    continue;
                }
                MakeWritable(p);
                res.Done.Add(p);
            }
            if (res.Done.Count > 0) Host.AfterCheckOut(res.Done.Select(Full));
            await SyncWebCardsAsync(res.Done, ct).ConfigureAwait(false);
            await LocksAsync(ct).ConfigureAwait(false);
            await RefreshPortalLocks().ConfigureAwait(false);
            res.Message = res.Done.Count > 0 ? "Checked out " + Plural(res.Done.Count, "file") + "." : null;
            return res;
        }, ct);

        // Only for files whose last data card change came from the website, so a normal check out opens nothing.
        private async Task SyncWebCardsAsync(IEnumerable<string> paths, CancellationToken ct)
        {
            VaultRules rules;
            try { rules = VaultRules.Load(Root); }
            catch (PdmException) { return; }
            foreach (var p in paths.Where(VaultPaths.IsCad))
            {
                var last = await G(ct, "log", "-1", "--format=%B", "--", VaultPaths.MetaFor(p)).ConfigureAwait(false);
                if (!last.Ok || !last.Out.Contains(WebCardSync.Trailer)) continue;
                var meta = MetaFile.Read(Root, p);
                if (meta == null) continue;
                try
                {
                    var info = Host.Describe(Full(p));
                    if (info == null) continue;
                    var changes = WebCardSync.Diff(rules, p, meta, info.Properties);
                    if (changes.Count > 0) Host.WriteProperties(Full(p), changes);
                    var materials = WebCardSync.MaterialDiff(p, meta, info);
                    if (materials.Count > 0) Host.SetMaterials(Full(p), materials);
                    var masses = WebCardSync.MassDiff(p, meta, info);
                    if (masses.Count > 0) Host.SetMeasuredMasses(Full(p), masses);
                    if (changes.Count + materials.Count + masses.Count > 0) Log.Info("Copied the website data card into " + p);
                }
                catch (PdmException ex) { Log.Warn("Website data card for " + p + ": " + ex.Message); }
            }
        }

        private void MakeWritable(string p)
        {
            try { var fi = new FileInfo(Full(p)); if (fi.Exists && fi.IsReadOnly) fi.IsReadOnly = false; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Warn("Writable " + p + ": " + ex.Message); }
        }

        // ---------------- Undo check out ----------------

        public Task<ActionResult> UndoCheckOutAsync(IList<string> paths, IProgress<OpProgress> progress, CancellationToken ct) => Exclusive(async () =>
        {
            var res = new ActionResult();
            var tracked = new HashSet<string>((await GCheck(ct, "ls-files", "-z").ConfigureAwait(false)).Out.Split('\0'), StringComparer.OrdinalIgnoreCase);
            var known = paths.Where(tracked.Contains).ToList();
            foreach (var p in paths.Where(p => !tracked.Contains(p)))
                res.Notes.Add(VaultPaths.FileName(p) + " is new and was never checked in, so it stays as it is.");
            if (known.Count == 0) return res;
            progress?.Report(new OpProgress("Putting back " + Plural(known.Count, "file")));
            var full = known.Select(Full).ToList();
            Host.BeforeFilesChange(full);
            try
            {
                var args = new List<string> { "restore", "--source=HEAD", "--staged", "--worktree", "--" };
                args.AddRange(known);
                await Git.CheckAsync(Root, args, ct).ConfigureAwait(false);
            }
            finally { Host.AfterFilesChange(full.Where(File.Exists)); }

            await FetchAsync(ct).ConfigureAwait(false);
            var locks = await LocksAsync(ct).ConfigureAwait(false);
            var mine = MineOf(locks);
            foreach (var p in known.Where(mine.Contains).ToList())
            {
                if (!Online) break;
                var r = await G(ct, "lfs", "unlock", p).ConfigureAwait(false);
                if (r.Ok) mine.Remove(p);
                else res.Problems.Add("Could not undo the check out of " + VaultPaths.FileName(p) + ". " + new GitException(new[] { "lfs" }, r).Message);
            }
            if (!Online && known.Any(mine.Contains))
                res.Notes.Add("You are offline. The files are back to the last version, but stay checked out until you are online.");
            FixReadOnly(known, mine);
            res.Done.AddRange(known);
            await LocksAsync(ct).ConfigureAwait(false);
            await RefreshPortalLocks().ConfigureAwait(false);
            res.Message = "Undid the check out of " + Plural(known.Count, "file") + ".";
            return res;
        }, ct);

        // ---------------- Check in ----------------

        // The server cannot take files over Settings.MaxFileMb. Says so before anything is sent.
        public string TooBig(string vaultPath)
        {
            if (Settings.MaxFileMb <= 0) return null;
            var f = new FileInfo(Full(vaultPath));
            if (!f.Exists || f.Length <= Settings.MaxFileMb * 1024L * 1024L) return null;
            var mb = Math.Ceiling(f.Length / 1024.0 / 1024.0);
            return VaultPaths.FileName(vaultPath) + " is " + mb + " MB. The server takes files up to " + Settings.MaxFileMb +
                " MB. Make it smaller, for example by splitting it into a few parts, then try again.";
        }

        public async Task<ActionResult> CheckInAsync(CheckInRequest req, IProgress<OpProgress> progress, CancellationToken ct)
        {
            try { return await CheckInCoreAsync(req, progress, ct).ConfigureAwait(false); }
            finally { try { Host.Finish(); } catch (Exception ex) { Log.Error("Host.Finish", ex); } }
        }

        private Task<ActionResult> CheckInCoreAsync(CheckInRequest req, IProgress<OpProgress> progress, CancellationToken ct) => Exclusive(async () =>
        {
            var res = new ActionResult();
            var comment = (req.Comment ?? "").Trim();
            if (comment.Length == 0) { res.Problems.Add("Write a short comment about what you changed."); return res; }
            if (req.Files.Count == 0) { res.Problems.Add("Pick at least one file to check in."); return res; }
            if (Online && Portal != null && await Portal.CheckAddinVersionAsync(ct).ConfigureAwait(false) is string update)
            { res.Problems.Add(update); return res; }

            progress?.Report(new OpProgress("Checking your files"));
            if (Online) await FetchAsync(ct).ConfigureAwait(false);
            var st = await StatusAsync(false, ct).ConfigureAwait(false);
            var set = new List<string>();
            string CanonicalPath(string p) => st.Get(p)?.Path ?? p;
            void AddFile(string p) { if (!set.Contains(p, StringComparer.OrdinalIgnoreCase)) set.Add(CanonicalPath(p)); }
            foreach (var f in req.Files) AddFile(f);
            if (Online && Portal != null)
            {
                foreach (var file in set.Select(st.Get).Where(f => f?.PortalState == "Revising" && f.PortalId.HasValue).ToList())
                {
                    var releases = await Portal.GetAsync<List<ReleaseInfo>>("/files/" + file.PortalId.Value + "/releases", ct).ConfigureAwait(false);
                    var release = releases?.FirstOrDefault();
                    if (release == null || release.DrawingPaths.Count == 0) continue;
                    AddFile(release.Path);
                    foreach (var drawing in release.DrawingPaths) AddFile(drawing);
                }
            }

            // 1. References: add new files they need, refuse files outside the vault.
            var infos = new Dictionary<string, CadInfo>(StringComparer.OrdinalIgnoreCase);
            for (var k = 0; k < set.Count; k++)
            {
                var p = set[k];
                if (!VaultPaths.IsCad(p) || !File.Exists(Full(p))) continue;
                progress?.Report(new OpProgress("Reading " + VaultPaths.FileName(p)));
                var info = Host.Describe(Full(p));
                if (info == null) continue;
                infos[p] = info;
                foreach (var dep in info.AllDependencies)
                {
                    var vp = ToVault(dep);
                    if (vp == null)
                    {
                        res.Problems.Add(VaultPaths.FileName(p) + " uses " + dep + ", which is outside the vault. Copy it into the vault, then try again.");
                        continue;
                    }
                    var ds = st.Get(vp);
                    if (ds != null && ds.New && !set.Contains(vp, StringComparer.OrdinalIgnoreCase))
                    {
                        AddFile(vp);
                        res.Notes.Add("Added the new file " + VaultPaths.FileName(vp) + ", because " + VaultPaths.FileName(p) + " uses it.");
                    }
                }
            }

            // 2. Only files I hold, and new files.
            foreach (var p in set)
            {
                var s = st.Get(p);
                if (s == null) { res.Problems.Add(VaultPaths.FileName(p) + " is not in the vault."); continue; }
                if (s.NotOnThisPc) { res.Problems.Add(s.Name + " is not on this PC yet. Choose Get latest first."); continue; }
                var tooBig = TooBig(p);
                if (tooBig != null) { res.Problems.Add(tooBig); continue; }
                if (s.New || !s.Lockable) continue;
                if (s.Lock == null || !s.LockMine)
                    res.Problems.Add(s.Lock != null
                        ? s.Lock.DisplayOwner + " has " + s.Name + " checked out. Only they can check it in."
                        : s.Name + " is not checked out by you. Check it out first.");
            }

            // 3. Data card.
            var rules = VaultRules.Load(Root);
            if (res.Problems.Count > 0) return res;
            var fills = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in infos)
            {
                var f = DataCard.Fill(rules, kv.Key, kv.Value.Properties, Auth.Current?.DisplayName);
                var merged = new Dictionary<string, string>(kv.Value.Properties, StringComparer.OrdinalIgnoreCase);
                foreach (var x in f) merged[x.Key] = x.Value;
                var configs = kv.Value.Configurations
                    .Select(c => new KeyValuePair<string, IDictionary<string, string>>(c.Name, c.Properties)).ToList();
                res.Problems.AddRange(DataCard.Check(rules, kv.Key, merged, configs));
                if (f.Count > 0) fills[kv.Key] = f;
            }
            if (res.Problems.Count > 0) return res;

            foreach (var kv in fills)
            {
                Host.WriteProperties(Full(kv.Key), kv.Value);
                foreach (var x in kv.Value) infos[kv.Key].Properties[x.Key] = x.Value;
            }

            // 4. Save everything, then previews.
            progress?.Report(new OpProgress("Saving"));
            Host.SaveAll(set.Select(Full));
            var tmp = Path.Combine(DataDir, "tmp");
            Directory.CreateDirectory(tmp);
            var previews = new Dictionary<string, Previews>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in DeferPreviews ? Enumerable.Empty<string>() : infos.Keys)
            {
                progress?.Report(new OpProgress("Making a preview of " + VaultPaths.FileName(p)));
                try { var pv = Host.MakePreviews(Full(p), tmp); if (pv != null) previews[p] = pv; }
                catch (Exception ex) { Log.Error("Preview " + p, ex); }
            }

            // 5. Meta files.
            var metas = new List<string>();
            foreach (var p in set.Where(VaultPaths.IsCad))
            {
                if (!File.Exists(Full(p))) continue;
                infos.TryGetValue(p, out var info);
                if (info == null && MetaFile.Read(Root, p) is System.Text.Json.Nodes.JsonObject saved)
                {
                    var savedProblem = MetaFile.Check(Root, p, saved);
                    if (savedProblem != null) res.Problems.Add(savedProblem);
                    else metas.Add(VaultPaths.MetaFor(p));
                    continue;
                }
                var number = info != null && info.Properties.TryGetValue("Number", out var n) && !string.IsNullOrWhiteSpace(n)
                    ? n : rules.NumberFromName(VaultPaths.FileName(p));
                var sw = info != null && info.SwVersion > 0 ? info.SwVersion : rules.SwVersion;
                var problem = MetaFile.Write(Root, p, MetaFile.Build(p, number, sw, info, Root, CanonicalPath));
                if (problem != null) res.Problems.Add(problem);
                else metas.Add(VaultPaths.MetaFor(p));
            }
            if (res.Problems.Count > 0) return res;

            // 6. Commit.
            progress?.Report(new OpProgress("Saving the new version"));
            var add = new List<string> { "add", "-A", "--" };
            add.AddRange(set);
            add.AddRange(metas);
            await Git.CheckAsync(Root, add, ct).ConfigureAwait(false);
            var commitPaths = set.Concat(metas).ToList();
            if (req.MovedFrom != null)
            {
                CheckedCadPath(req.MovedFrom);
                commitPaths.Add(req.MovedFrom);
                var oldMeta = VaultPaths.MetaFor(req.MovedFrom);
                if ((await G(ct, "cat-file", "-e", "HEAD:" + oldMeta).ConfigureAwait(false)).Ok) commitPaths.Add(oldMeta);
            }
            var staged = await Git.RunAsync(Root, new[] { "diff", "--cached", "--quiet", "--" }.Concat(commitPaths), ct).ConfigureAwait(false);
            var queue = OfflineQueue.Load(Root);
            var entry = new OfflineQueue.Entry { Comment = comment, Files = new List<string>(set), Keep = req.KeepCheckedOut, At = DateTimeOffset.UtcNow };
            if (req.MovedFrom != null) entry.Files.Add(req.MovedFrom);
            entry.ExpectedLocks = entry.Files.Select(st.Get).Where(s => s?.LockMine == true && s.Lock != null)
                .ToDictionary(s => s.Path, s => s.Lock.Id, StringComparer.OrdinalIgnoreCase);
            if (req.Release) entry.PushOptions.Add("pdm-release");
            foreach (var state in set.Select(st.Get).Where(f => f?.PortalState == "Revising" && !string.IsNullOrEmpty(f.Number)))
                entry.PushOptions.Add("pdm-revise=" + state.Number);
            if (!staged.Ok)
            {
                var args = new List<string> { "commit", "--only", "--quiet", "--no-verify", "-m", comment };
                if (req.ReleaseIntent != null) args.AddRange(new[] { "-m", "Pdm-Release-Intent: " + req.ReleaseIntent });
                args.Add("--");
                await Git.CheckAsync(Root, args.Concat(commitPaths), ct).ConfigureAwait(false);
                entry.Commit = (await GCheck(ct, "rev-parse", "HEAD").ConfigureAwait(false)).Out.Trim();
                res.Commit = entry.Commit;
            }
            else res.Notes.Add("Nothing changed in these files, so no new version was made.");
            queue.Entries.Add(entry);
            queue.Save(Root);
            if (req.LocalVersionSaved != null)
            {
                var sha = entry.Commit;
                if (string.IsNullOrEmpty(sha))
                    sha = (await GCheck(ct, "log", "-1", "--format=%H", "HEAD", "--", req.Files[0]).ConfigureAwait(false)).Out.Trim();
                await req.LocalVersionSaved(sha).ConfigureAwait(false);
            }
            // Previews are filed under the content id Git committed (the LFS oid), read from Git, not from the file SOLIDWORKS holds open.
            var previewQueue = new PreviewQueue(DataDir);
            var previewPaths = DeferPreviews ? infos.Keys.AsEnumerable() : previews.Keys;
            foreach (var path in previewPaths)
            {
                try
                {
                    var oid = await LfsOidAtHeadAsync(path, ct).ConfigureAwait(false);
                    if (oid == null) continue;
                    if (DeferPreviews) previewQueue.Schedule(oid, path, entry.Commit);
                    else previewQueue.Add(oid, path, previews[path]);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException)) { Log.Error("Queue preview " + path, ex); }
            }

            // 7. Send it, then release the check outs.
            var sent = await SendAsync(progress, ct).ConfigureAwait(false);
            res.Problems.AddRange(sent.Problems);
            res.Unsaved.AddRange(sent.Unsaved);
            res.Notes.AddRange(sent.Notes);
            res.Queued = sent.Queued;
            res.Done.AddRange(set);
            res.Message = sent.Queued
                ? "You are offline. Your check in is saved on this PC and goes to the server when you are back online."
                : sent.Ok ? "Checked in " + Plural(set.Count, "file") + "." : sent.Message;
            return res;
        }, ct);

        // Downloads files that are only pointers here (outside the picked folders).
        public Task<ActionResult> DownloadAsync(IList<string> paths, IProgress<OpProgress> progress, CancellationToken ct) => Exclusive(async () =>
        {
            var res = new ActionResult();
            var r = await LfsWithProgress(ct, progress, "Downloading", "lfs", "pull", "--include", string.Join(",", paths), "--exclude", "").ConfigureAwait(false);
            if (!r.Ok) throw new GitException(new[] { "lfs" }, r);
            res.Done.AddRange(paths);
            res.Message = "Downloaded " + Plural(paths.Count, "file") + ".";
            return res;
        }, ct);

        // Who changed a file last, when and why.
        public async Task<(string Author, DateTimeOffset When, string Comment)?> LastChangeAsync(string vaultPath, CancellationToken ct)
        {
            var r = await Git.RunAsync(Root, new[] { "log", "-1", "--format=%an%x09%aI%x09%s", "--", vaultPath }, ct, new GitOptions { Quiet = true }).ConfigureAwait(false);
            var parts = r.Out.Trim().Split(new[] { '\t' }, 3);
            if (!r.Ok || parts.Length < 3 || !DateTimeOffset.TryParse(parts[1], out var when)) return null;
            return (parts[0], when, parts[2]);
        }

        public Task<ActionResult> SendQueuedAsync(IProgress<OpProgress> progress, CancellationToken ct) =>
            Exclusive(() => SendAsync(progress, ct), ct);

        // Pushes waiting check ins: get the newest server version, put ours on top, push, then release check outs.
        private Task<ActionResult> SendAsync(IProgress<OpProgress> progress, CancellationToken ct) =>
            ForegroundTransferAsync(() => SendCoreAsync(progress, ct));

        private async Task<ActionResult> SendCoreAsync(IProgress<OpProgress> progress, CancellationToken ct)
        {
            var res = new ActionResult();
            var queue = OfflineQueue.Load(Root);
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                progress?.Report(new OpProgress("Getting the newest version"));
                if (!await FetchAsync(ct).ConfigureAwait(false)) { res.Queued = true; return res; }
                if (await AheadAsync(ct).ConfigureAwait(false) > 0)
                {
                    var checkedLockIds = new List<string>();
                    var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in queue.Entries)
                    {
                        if (entry.ExpectedLocks != null)
                        {
                            foreach (var item in entry.ExpectedLocks) expected[item.Key] = item.Value;
                        }
                        else if (!string.IsNullOrEmpty(entry.Commit))
                        {
                            var old = await GCheck(ct, "diff-tree", "--no-commit-id", "--no-renames", "-r", "--name-only",
                                "--diff-filter=MDT", "-z", entry.Commit).ConfigureAwait(false);
                            foreach (var path in old.Out.Split('\0').Where(p => p.Length > 0 && IsLockable(p)))
                                if (!expected.ContainsKey(path)) expected[path] = null;
                        }
                    }
                    if (expected.Count > 0)
                    {
                        var check = await G(ct, "lfs", "locks", "--json").ConfigureAwait(false);
                        if (!check.Ok)
                        {
                            var problem = new GitException(new[] { "lfs", "locks" }, check);
                            if (!problem.Offline) throw problem;
                            SetOnline(false);
                            res.Queued = true;
                            return res;
                        }
                        var mineNow = StatusMerge.ParseLocks(check.Out).Where(l => l.Owner.Equals(Me, StringComparison.OrdinalIgnoreCase))
                            .ToDictionary(l => l.Path, l => l.Id, StringComparer.OrdinalIgnoreCase);
                        foreach (var item in expected)
                        {
                            if (mineNow.TryGetValue(item.Key, out var id) && (item.Value == null || item.Value == id))
                                checkedLockIds.Add(id);
                            else
                                res.Problems.Add("The check out for " + VaultPaths.FileName(item.Key) +
                                    " changed before this check in was sent. Your saved changes are on this PC. Ask an admin to help recover them.");
                        }
                        if (res.Problems.Count > 0) return res;
                    }
                    if (Portal != null && await Portal.CheckAddinVersionAsync(ct).ConfigureAwait(false) is string update)
                    { res.Problems.Add(update); return res; }
                    if (!(await G(ct, "merge-base", "--is-ancestor", Origin, "HEAD").ConfigureAwait(false)).Ok)
                    {
                        var fork = (await GCheck(ct, "merge-base", "HEAD", Origin).ConfigureAwait(false)).Out.Trim();
                        var changes = await Task.WhenAll(GCheck(ct, "diff", "--name-only", "-z", "--no-renames", fork, "HEAD"),
                            GCheck(ct, "diff", "--name-only", "-z", "--no-renames", fork, Origin)).ConfigureAwait(false);
                        var touched = changes.SelectMany(diff => diff.Out.Split('\0')).Where(p => p.Length > 0 && VaultPaths.IsCad(p))
                            .Select(Full).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        res.Unsaved.AddRange(Host.UnsavedAmong(touched));
                        if (res.Unsaved.Count > 0)
                        {
                            res.Message = "Save or close these files before sending your check in: " + string.Join(", ", res.Unsaved) + ".";
                            return res;
                        }
                        Host.BeforeFilesChange(touched);
                        try
                        {
                            var rebase = await G(ct, "rebase", "--autostash", Origin).ConfigureAwait(false);
                            if (!rebase.Ok)
                            {
                                var abort = await G(ct, "rebase", "--abort").ConfigureAwait(false);
                                res.Problems.Add(abort.Ok || !Directory.Exists(Path.Combine(Root, ".git", "rebase-merge")) &&
                                    !Directory.Exists(Path.Combine(Root, ".git", "rebase-apply"))
                                    ? "Your check in clashes with a change on the server. Tell an admin. Your files are safe on this PC."
                                    : "Git could not finish or undo the check in. Leave the vault open and tell an admin.");
                                return res;
                            }
                        }
                        finally { Host.AfterFilesChange(touched.Where(File.Exists)); }
                    }
                    progress?.Report(new OpProgress("Sending to the server"));
                    var push = await LfsPushWithProgress(progress, queue, checkedLockIds, ct).ConfigureAwait(false);
                    if (!push.Ok)
                    {
                        var ge = new GitException(new[] { "push" }, push);
                        if (ge.Offline) { SetOnline(false); res.Queued = true; return res; }
                        var hook = HookMessage.From(push.Err);
                        if (hook == null && HookMessage.FromLfs(push.Out + "\n" + push.Err) != null)
                            hook = await LockRefusalAsync(ct).ConfigureAwait(false) ?? HookMessage.FromLfs(push.Out + "\n" + push.Err);
                        if (hook != null)
                        {
                            if (hook.Contains("Update 6147 PDM to version "))
                            { res.Problems.Add(hook); return res; }
                            // Take the commits back off, so the files are just changed again and can be fixed.
                            await G(ct, "reset", "--mixed", "--quiet", Origin).ConfigureAwait(false);
                            queue.Entries.Clear();
                            queue.Save(Root);
                            res.Problems.Add(hook);
                            res.Message = hook;
                            return res;
                        }
                        if (HookMessage.IsBehind(push.Err) && attempt < 3) continue;
                        throw ge;
                    }
                }
                break;
            }

            // A staged release holds its own locks until the portal records the revision.
            if (queue.Entries.All(e => e.Keep && e.PushOptions.Contains("pdm-release")))
            {
                queue.Entries.Clear();
                queue.Save(Root);
                return res;
            }

            // Release the check outs.
            var mine = MineOf(await LocksAsync(ct).ConfigureAwait(false));
            foreach (var e in queue.Entries.Where(e => !e.Keep))
                foreach (var p in e.Files.Where(mine.Contains).ToList())
                {
                    var r = await G(ct, "lfs", "unlock", p).ConfigureAwait(false);
                    if (r.Ok) mine.Remove(p);
                    else res.Notes.Add(VaultPaths.FileName(p) + " is checked in but still checked out to you. " + new GitException(new[] { "lfs" }, r).Message);
                }
            FixReadOnly(queue.Entries.SelectMany(e => e.Files), mine);
            queue.Entries.Clear();
            queue.Save(Root);
            await LocksAsync(ct).ConfigureAwait(false);
            await RefreshPortalLocks().ConfigureAwait(false);
            return res;
        }

        // The LFS oid of a file as committed: the "oid sha256:..." line of its pointer at HEAD.
        public Task<string> LfsOidAtHeadAsync(string vaultPath, CancellationToken ct) =>
            LfsOidAtAsync("HEAD", vaultPath, ct);

        public async Task<string> LfsOidAtAsync(string commit, string vaultPath, CancellationToken ct)
        {
            var r = await Git.RunAsync(Root, new[] { "cat-file", "-p", commit + ":" + vaultPath }, ct, new GitOptions { Quiet = true }).ConfigureAwait(false);
            if (!r.Ok) return null;
            var line = r.Out.Split('\n').FirstOrDefault(l => l.StartsWith("oid sha256:", StringComparison.Ordinal));
            return line?.Substring("oid sha256:".Length).Trim();
        }

        // git-lfs refused the push for locks. Say which files and who has them, in the hook's words.
        private async Task<string> LockRefusalAsync(CancellationToken ct)
        {
            var r = await G(ct, "diff", "--name-only", "-z", "--no-renames", Origin + "..HEAD").ConfigureAwait(false);
            var pushed = new HashSet<string>(r.Out.Split('\0').Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            var lines = (await LocksAsync(ct).ConfigureAwait(false))
                .Where(l => pushed.Contains(l.Path) && !string.Equals(l.Owner, Me, StringComparison.OrdinalIgnoreCase))
                .Select(l => VaultPaths.FileName(l.Path) + " is checked out by " + l.Owner + ". Ask " + l.Owner + " to check it in first.")
                .ToList();
            return lines.Count == 0 ? null : HookMessage.Start + "\n" + string.Join("\n", lines);
        }

        private Task<GitResult> LfsPushWithProgress(IProgress<OpProgress> progress, OfflineQueue queue, IList<string> checkedLockIds, CancellationToken ct)
        {
            var args = new List<string>
            {
                "-c", "lfs.activitytimeout=30", "-c", "lfs.transfer.maxretries=2",
                "push", "-o", "pdm-client=" + PortalClient.BuildVersion
            };
            foreach (var option in queue.Entries.SelectMany(e => e.PushOptions).Concat(checkedLockIds.Select(id => "pdm-lock=" + id)).Distinct())
            {
                args.Add("-o");
                args.Add(option);
            }
            args.Add("origin");
            args.Add("HEAD:refs/heads/" + Settings.Branch);
            return LfsWithProgress(ct, progress, "Uploading", args.ToArray());
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Git;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed class OpProgress
    {
        public string Text { get; set; } = "";
        public int Done { get; set; }
        public int Total { get; set; }
        public OpProgress(string text, int done = 0, int total = 0) { Text = text; Done = done; Total = total; }
    }

    public sealed class VaultStatus
    {
        public Dictionary<string, FileStatus> Files { get; set; } = new Dictionary<string, FileStatus>(StringComparer.OrdinalIgnoreCase);
        public bool Online { get; set; }
        public int QueuedCheckIns { get; set; }
        public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
        public string Problem { get; set; }

        // Every folder in the vault, also ones that only hold a README.txt.
        public List<string> Folders { get; set; } = new List<string>();

        public FileStatus Get(string vaultPath) => vaultPath != null && Files.TryGetValue(vaultPath, out var s) ? s : null;
    }

    // One clone of the vault on this PC, for one signed in person.
    public sealed partial class Vault
    {
        public PdmSettings Settings { get; }
        public string Root { get; }
        public string DataDir { get; }
        public string Profile { get; }
        public GitRunner Git { get; }
        public AuthService Auth { get; }
        public PortalClient Portal { get; }
        public ICadHost Host { get; set; }
        public bool DeferPreviews { get; set; }
        public bool Online { get; private set; } = true;

        public event Action<bool> OnlineChanged;

        private HashSet<string> _lockable;
        private Dictionary<string, PortalFileState> _portalStates = new Dictionary<string, PortalFileState>(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _busy = new SemaphoreSlim(1, 1);

        public Vault(PdmSettings settings, string root, string dataDir, string profile, GitRunner git, AuthService auth, PortalClient portal, ICadHost host)
        {
            Settings = settings;
            Root = Path.GetFullPath(root);
            DataDir = dataDir;
            Profile = string.IsNullOrEmpty(profile) ? "default" : profile;
            Git = git;
            Auth = auth;
            Portal = portal;
            Host = host ?? new NoCadHost();
        }

        public string Me => Auth.Current?.Login ?? "";
        public string Origin => "origin/" + Settings.Branch;

        public static bool IsClone(string path) => Directory.Exists(Path.Combine(path, ".git"));

        public HashSet<string> LockableExts
        {
            get
            {
                if (_lockable != null) return _lockable;
                var f = Path.Combine(Root, ".gitattributes");
                return _lockable = VaultPaths.LockableExtensions(File.Exists(f) ? File.ReadAllText(f) : "");
            }
        }

        public bool IsLockable(string vaultPath) => VaultPaths.IsLockable(LockableExts, vaultPath);

        public string Full(string vaultPath) => VaultPaths.ToFull(Root, vaultPath);
        public string ToVault(string fullPath) => VaultPaths.ToVault(Root, fullPath);

        // One Git job at a time per vault, so two buttons never race.
        public async Task<T> Exclusive<T>(Func<Task<T>> work, CancellationToken ct)
        {
            await _busy.WaitAsync(ct).ConfigureAwait(false);
            try { return await work().ConfigureAwait(false); }
            finally { _busy.Release(); }
        }

        private readonly object _transferGate = new object();
        private CancellationTokenSource _backgroundTransfer;
        private int _foregroundTransfers;

        public async Task<bool> BackgroundTransferAsync(Func<CancellationToken, Task> transfer, CancellationToken ct)
        {
            CancellationTokenSource source;
            lock (_transferGate)
            {
                if (_foregroundTransfers > 0 || _backgroundTransfer != null) return false;
                source = _backgroundTransfer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            }
            try
            {
                await transfer(source.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested && !ct.IsCancellationRequested) { return false; }
            finally
            {
                lock (_transferGate)
                {
                    _backgroundTransfer = null;
                    source.Dispose();
                }
            }
        }

        private async Task<T> ForegroundTransferAsync<T>(Func<Task<T>> transfer)
        {
            lock (_transferGate)
            {
                ++_foregroundTransfers;
                _backgroundTransfer?.Cancel();
            }
            try { return await transfer().ConfigureAwait(false); }
            finally { lock (_transferGate) --_foregroundTransfers; }
        }

        internal Task<GitResult> G(params string[] args) => Git.RunAsync(Root, args);
        internal Task<GitResult> G(CancellationToken ct, params string[] args) => Git.RunAsync(Root, args, ct);
        internal Task<GitResult> GCheck(CancellationToken ct, params string[] args) => Git.CheckAsync(Root, args, ct);

        internal void SetOnline(bool on)
        {
            if (Online == on) return;
            Online = on;
            Log.Info(on ? "Server reachable" : "Server not reachable, working offline");
            try { OnlineChanged?.Invoke(on); } catch (Exception ex) { Log.Error("OnlineChanged", ex); }
        }

        // Fetch from the server. Returns false (and goes offline) when it can't be reached.
        public async Task<bool> FetchAsync(CancellationToken ct, IProgress<OpProgress> progress = null)
        {
            var opt = new GitOptions();
            if (progress != null) opt.OnErrLine = l => { var t = ProgressWords.FromGit(l); if (t != null) progress.Report(new OpProgress(t)); };
            var r = await Git.RunAsync(Root, new[] { "fetch", "--prune", "--progress", "origin" }, ct, opt).ConfigureAwait(false);
            if (r.Ok) { SetOnline(true); return true; }
            var ex = new GitException(new[] { "fetch" }, r);
            if (ex.Offline) { SetOnline(false); return false; }
            throw ex;
        }

        private Dictionary<string, string> _lockNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public async Task<VaultStatus> StatusAsync(bool fetch, CancellationToken ct)
        {
            var st = new VaultStatus();
            if (fetch)
            {
                try { await FetchAsync(ct).ConfigureAwait(false); }
                catch (PdmException ex) { st.Problem = ex.Message; }
            }
            st.Online = Online;
            var inputs = new StatusInputs { Me = Me, LockableExts = LockableExts };

            var ls = await GCheck(ct, "ls-files", "-z").ConfigureAwait(false);
            inputs.Tracked = ls.Out.Split('\0').Where(s => s.Length > 0).ToList();
            var status = await GCheck(ct, "status", "--porcelain=v2", "-z", "--untracked-files=all").ConfigureAwait(false);
            inputs.Local = StatusMerge.ParsePorcelainV2(status.Out);
            if (await HasRef(Origin, ct).ConfigureAwait(false))
            {
                var diff = await GCheck(ct, "diff", "--name-status", "-z", "--no-renames", "HEAD..." + Origin).ConfigureAwait(false);
                inputs.Server = StatusMerge.ParseNameStatus(diff.Out);
            }
            inputs.Locks = await LocksAsync(ct).ConfigureAwait(false);
            inputs.Pointers = await PointersAsync(ct).ConfigureAwait(false);
            var queue = OfflineQueue.Load(Root);
            inputs.Queued = new HashSet<string>(queue.Entries.SelectMany(e => e.Files), StringComparer.OrdinalIgnoreCase);
            st.QueuedCheckIns = queue.Entries.Count;

            if (Online && Portal != null)
            {
                try
                {
                    _portalStates = await Portal.FileStatesAsync(ct).ConfigureAwait(false);
                    if (inputs.Locks.Any(l => !string.Equals(l.Owner, Me, StringComparison.OrdinalIgnoreCase)))
                    {
                        var portalLocks = await Portal.LocksAsync(ct).ConfigureAwait(false);
                        _lockNames = (portalLocks ?? new List<LockInfo>()).Where(l => !string.IsNullOrWhiteSpace(l.OwnerName))
                            .GroupBy(l => l.Owner, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.First().OwnerName, StringComparer.OrdinalIgnoreCase);
                    }
                }
                catch (PdmException ex) { Log.Warn("Portal states: " + ex.Message); }
            }
            var names = _lockNames;
            foreach (var held in inputs.Locks)
                if (names.TryGetValue(held.Owner, out var name)) held.OwnerName = name;
            inputs.Portal = _portalStates;
            st.Files = StatusMerge.Merge(inputs);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in inputs.Tracked.Concat(inputs.Local.Select(e => e.Path)).Concat(inputs.Server.Select(e => e.Path)))
                for (var f = VaultPaths.Folder(p); f.Length > 0 && folders.Add(f); f = VaultPaths.Folder(f)) { }
            st.Folders = folders.ToList();
            return st;
        }

        public async Task<bool> HasRef(string name, CancellationToken ct) =>
            (await G(ct, "rev-parse", "--verify", "--quiet", name).ConfigureAwait(false)).Ok;

        // Server locks. Saved to a cache so the pane still shows who has what while offline.
        public async Task<List<LockInfo>> LocksAsync(CancellationToken ct)
        {
            var cache = Path.Combine(Root, ".git", "pdm-locks.json");
            if (Online)
            {
                var r = await G(ct, "lfs", "locks", "--json").ConfigureAwait(false);
                if (r.Ok)
                {
                    try { File.WriteAllText(cache, r.Out); } catch (IOException) { }
                    return StatusMerge.ParseLocks(r.Out);
                }
                if (new GitException(new[] { "lfs" }, r).Offline) SetOnline(false);
                else Log.Warn("Could not list check outs: " + r.Err.Trim());
            }
            try { return File.Exists(cache) ? StatusMerge.ParseLocks(File.ReadAllText(cache)) : new List<LockInfo>(); }
            catch (Exception) { return new List<LockInfo>(); }
        }

        // LFS files that are only pointers here: "oid - path" in git lfs ls-files.
        private async Task<HashSet<string>> PointersAsync(CancellationToken ct)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var r = await G(ct, "lfs", "ls-files").ConfigureAwait(false);
            if (!r.Ok) return set;
            foreach (var line in r.Out.Split('\n'))
            {
                var l = line.TrimEnd('\r');
                var sp = l.IndexOf(' ');
                if (sp < 0 || l.Length < sp + 3) continue;
                if (l[sp + 1] == '-') set.Add(l.Substring(sp + 3));
            }
            return set;
        }

        // Lockable files are read-only unless I hold the lock. git-lfs mostly does this; this pass makes sure.
        public void FixReadOnly(IEnumerable<string> vaultPaths, ICollection<string> mine)
        {
            var locked = new List<string>();
            foreach (var p in vaultPaths)
            {
                if (!IsLockable(p)) continue;
                var f = Full(p);
                try
                {
                    var fi = new FileInfo(f);
                    if (!fi.Exists) continue;
                    var shouldBeRO = !mine.Contains(p, StringComparer.OrdinalIgnoreCase);
                    if (fi.IsReadOnly != shouldBeRO) fi.IsReadOnly = shouldBeRO;
                    if (shouldBeRO) locked.Add(f);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Warn("Read-only flag on " + p + ": " + ex.Message); }
            }
            // SOLIDWORKS keeps an open file read-write until told, so an edit would not ask to check it out.
            if (locked.Count == 0) return;
            try { Host.AfterCheckOutEnds(locked); }
            catch (Exception ex) { Log.Warn("Read-only state in SOLIDWORKS: " + ex.Message); }
        }

        // Runs git lfs with a progress file, so we can say "Downloading 12 of 40 files".
        internal async Task<GitResult> LfsWithProgress(CancellationToken ct, IProgress<OpProgress> progress, string verb, params string[] args)
        {
            var file = Path.Combine(DataDir, "lfs-progress-" + Guid.NewGuid().ToString("N") + ".txt");
            var opt = new GitOptions();
            opt.Env["GIT_LFS_PROGRESS"] = file;
            // Command line settings, so clones made before these values changed get them too.
            var all = new[]
            {
                "-c", "lfs.concurrenttransfers=" + Settings.LfsConcurrentTransfers,
                "-c", "lfs.transfer.maxretries=" + Settings.LfsMaxRetries,
            }.Concat(args).ToArray();
            using (var watch = new LfsProgressWatcher(file, verb, progress))
            {
                try { return await Git.RunAsync(Root, all, ct, opt).ConfigureAwait(false); }
                finally { watch.Stop(); try { File.Delete(file); } catch { } }
            }
        }
    }

    // Turns git and git-lfs progress lines into short plain words.
    public static class ProgressWords
    {
        public static string FromGit(string line)
        {
            if (line == null) return null;
            var l = line.Trim();
            if (l.StartsWith("remote:")) l = l.Substring(7).Trim();
            var pct = System.Text.RegularExpressions.Regex.Match(l, @"(\d+)%");
            string p = pct.Success ? ", " + pct.Groups[1].Value + "%" : "";
            if (l.StartsWith("Receiving objects")) return "Getting the file list" + p;
            if (l.StartsWith("Resolving deltas")) return "Unpacking the file list" + p;
            if (l.StartsWith("Counting objects") || l.StartsWith("Enumerating objects") || l.StartsWith("Compressing objects")) return "Preparing" + p;
            if (l.StartsWith("Writing objects")) return "Sending" + p;
            if (l.StartsWith("Updating files")) return "Updating files" + p;
            return null;
        }

        // A GIT_LFS_PROGRESS line: "download 12/40 1048576/4194304 path"
        public static OpProgress FromLfs(string line, string verb)
        {
            var t = new LfsTally();
            t.Add(line);
            return t.Progress(verb);
        }
    }

    // Counts finished files from all GIT_LFS_PROGRESS lines. The "12/40" in a line is the index of the file
    // being sent, which jumps around with parallel transfers and retries, so it is not used as the count.
    public sealed class LfsTally
    {
        private sealed class Phase
        {
            public readonly Dictionary<string, bool> Files = new Dictionary<string, bool>(StringComparer.Ordinal);
            public int Total;
            public int Done => Files.Values.Count(d => d);
        }

        private readonly Dictionary<string, Phase> _phases = new Dictionary<string, Phase>(StringComparer.Ordinal);

        public void Add(string line)
        {
            var parts = (line ?? "").Split(new[] { ' ' }, 4);
            if (parts.Length < 3) return;
            var nm = parts[1].Split('/');
            var bytes = parts[2].Split('/');
            if (nm.Length != 2 || !int.TryParse(nm[1], out var total)) return;
            if (bytes.Length != 2 || !long.TryParse(bytes[0], out var got) || !long.TryParse(bytes[1], out var size)) return;
            if (!_phases.TryGetValue(parts[0], out var ph)) _phases[parts[0]] = ph = new Phase();
            ph.Total = Math.Max(ph.Total, total);
            var name = parts.Length > 3 ? parts[3] : parts[1];
            ph.Files.TryGetValue(name, out var was);
            ph.Files[name] = was || got >= size;
        }

        public OpProgress Progress(string verb)
        {
            _phases.TryGetValue("download", out var down);
            _phases.TryGetValue("checkout", out var check);
            _phases.TryGetValue("upload", out var up);
            var ph = up ?? down;
            var words = verb;
            if (check != null && (ph == null || ph.Done >= ph.Total)) { ph = check; words = "Updating"; }
            if (ph == null) ph = _phases.Values.FirstOrDefault();
            if (ph == null) return null;
            var done = ph.Done;
            var total = Math.Max(ph.Total, done);
            return new OpProgress(words + " " + done + " of " + total + (total == 1 ? " file" : " files"), done, total);
        }
    }

    internal sealed class LfsProgressWatcher : IDisposable
    {
        private readonly Timer _timer;
        private readonly string _file;
        private readonly string _verb;
        private readonly IProgress<OpProgress> _progress;
        private readonly LfsTally _tally = new LfsTally();
        private readonly object _gate = new object();
        private long _read;
        private string _last;

        public LfsProgressWatcher(string file, string verb, IProgress<OpProgress> progress)
        {
            _file = file;
            _verb = verb;
            _progress = progress;
            if (progress != null) _timer = new Timer(_ => Tick(), null, 300, 300);
        }

        private void Tick(bool wait = false)
        {
            if (wait) Monitor.Enter(_gate);
            else if (!Monitor.TryEnter(_gate)) return;
            try
            {
                if (!File.Exists(_file)) return;
                byte[] bytes;
                using (var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length <= _read) return;
                    fs.Seek(_read, SeekOrigin.Begin);
                    bytes = new byte[fs.Length - _read];
                    var n = 0;
                    while (n < bytes.Length) { var k = fs.Read(bytes, n, bytes.Length - n); if (k <= 0) break; n += k; }
                    if (n < bytes.Length) Array.Resize(ref bytes, n);
                }
                // Only whole lines. A half written line is read on the next tick.
                var end = Array.LastIndexOf(bytes, (byte)'\n');
                if (end < 0) return;
                _read += end + 1;
                foreach (var line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n')) _tally.Add(line.TrimEnd('\r'));
                var p = _tally.Progress(_verb);
                if (p == null || p.Text == _last) return;
                _last = p.Text;
                _progress.Report(p);
            }
            catch (IOException) { }
            finally { Monitor.Exit(_gate); }
        }

        public void Stop()
        {
            _timer?.Dispose();
            if (_progress != null) Tick(true);
        }

        public void Dispose() => Stop();
    }
}

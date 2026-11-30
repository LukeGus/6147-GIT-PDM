using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Frc6147.Pdm.AddIn.Ui;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;
using Frc6147.Pdm.Windows;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Frc6147.Pdm.AddIn
{
    internal enum Screen { SignIn, Setup, Main }

    internal enum MessageKind { Info, Success, Warning, Error }

    internal sealed class PaneMessage
    {
        public MessageKind Kind { get; set; }
        public string Text { get; set; } = "";
        public string ActionText { get; set; }
        public Action Action { get; set; }
    }

    // State and actions behind the pane. Lives on SOLIDWORKS's UI thread; Git work runs in the background.
    internal sealed class PdmApp
    {
        public PdmSettings Settings { get; }
        public PdmSession Session { get; }
        public SwHost Host { get; }
        public Vault Vault { get; private set; }
        public Dispatcher Ui { get; }

        public Screen Screen { get; private set; } = Screen.SignIn;
        public VaultStatus Status { get; private set; }
        public List<string> Notices { get; private set; } = new List<string>();
        public bool Busy { get; private set; }
        public OpProgress Progress { get; private set; }
        public PaneMessage Message { get; private set; }
        public bool LiveConnected => _events?.Connected == true;
        public bool Online => Vault != null && Vault.Online;
        public VaultRules Rules { get; private set; }

        // Setup screen
        public string SetupPath { get; private set; }
        public string SetupNote { get; private set; }
        public List<string> FolderChoices { get; private set; } = new List<string>();
        public List<string> PickedFolders { get; private set; } = new List<string>();
        public bool ChangingFolders { get; private set; }

        public event Action Changed;
        internal Func<Task> BackgroundCadWork { get; set; }
        internal Func<Task> ResumeCadRelease { get; set; }
        internal Func<bool> PaneActionInProgress { get; set; }

        private readonly SldWorks _sw;
        private readonly Dictionary<object, DocWatch> _docs = new Dictionary<object, DocWatch>();
        private EventStream _events;
        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _soonTimer;
        private readonly DispatcherTimer _previewTimer;
        private bool _closed;
        private bool _soonFetch;
        private bool _warnedVersion;
        private bool _flushingPreviews;
        private bool _previewRetryScheduled;
        private readonly Func<DateTimeOffset> _noticeTime;

        public PdmApp(SldWorks sw, Dispatcher ui, PdmSettings settings, Func<DateTimeOffset> noticeTime = null, PdmSession session = null)
        {
            _sw = sw;
            Ui = ui;
            Settings = settings;
            _noticeTime = noticeTime ?? (() => DateTimeOffset.Now);
            Session = session ?? new PdmSession(settings, "default", "addin");
            Host = new SwHost(sw, ui);
            _refreshTimer = new DispatcherTimer(TimeSpan.FromMinutes(2), DispatcherPriority.Background, (s, e) => _ = RefreshIncomingAsync(), ui);
            _soonTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (s, e) =>
            {
                _soonTimer.Stop();
                var f = _soonFetch;
                _soonFetch = false;
                _ = f ? RefreshIncomingAsync() : RefreshAsync(false);
            }, ui);
            _soonTimer.Stop();
            _previewTimer = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (s, e) => _ = FlushPreviewsAsync(), ui);
            _previewTimer.Stop();
        }

        public bool IsAdmin { get; private set; }

        public string Me => Session.Auth.Current?.DisplayName ?? "";

        private void Raise() => Changed?.Invoke();

        public void Post(Action a) => Ui.BeginInvoke(new Action(() =>
        {
            try { a(); } catch (Exception ex) { Log.Error("Post", ex); }
        }));

        // ---------------- Start, sign in, setup ----------------

        public void Start()
        {
            if (!Session.Auth.SignedIn) { Screen = Screen.SignIn; Raise(); return; }
            var path = Session.State.VaultPath;
            if (path == null || !Vault.IsClone(path)) { ShowSetup(); return; }
            OpenVault(path);
        }

        public async Task SignInAsync()
        {
            await Run("Waiting for you to sign in in your browser", async (p, ct) =>
            {
                await Session.Auth.SignInAsync(url => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }), ct);
                return null;
            }, refresh: false);
            if (Session.Auth.SignedIn) Start();
        }

        public void SignOut()
        {
            StopLive();
            IsAdmin = false;
            Session.Auth.SignOut();
            Vault = null;
            Status = null;
            Notices.Clear();
            Message = null;
            Screen = Screen.SignIn;
            Raise();
        }

        private void ShowSetup()
        {
            var (path, note) = VaultSetup.ChoosePath(Settings);
            SetupPath = path;
            SetupNote = note;
            FolderChoices = new List<string>();
            ChangingFolders = false;
            Screen = Screen.Setup;
            Raise();
        }

        public async Task SetupCloneAsync()
        {
            var v = Session.OpenVault(Host, SetupPath);
            var r = await Run("Setting up your vault", async (p, ct) =>
            {
                await VaultSetup.CloneAsync(v, new List<string>(), p, ct);
                return null;
            }, refresh: false);
            if (r == null) OpenVault(v.Root);
        }

        public async Task DownloadFoldersAsync(List<string> exclusions)
        {
            exclusions = exclusions.Where(f => !exclusions.Any(x => f.StartsWith(x + "/", StringComparison.OrdinalIgnoreCase))).ToList();
            var r = await Run("Saving download settings", async (p, ct) =>
            {
                await VaultSetup.SetDownloadExclusionsAsync(Vault, exclusions, p, ct);
                return null;
            }, refresh: false);
            if (r == null) OpenVault(Vault.Root);
        }

        public async Task ShowFolderPickerAsync()
        {
            if (Vault == null || Busy) return;
            FolderChoices = await VaultSetup.FolderChoicesAsync(Vault, CancellationToken.None);
            var excluded = await VaultSetup.DownloadExclusionsAsync(Vault, CancellationToken.None);
            PickedFolders = FolderChoices.Where(f => !excluded.Any(x => f.Equals(x, StringComparison.OrdinalIgnoreCase)
                || f.StartsWith(x + "/", StringComparison.OrdinalIgnoreCase))).ToList();
            SetupPath = Vault.Root;
            SetupNote = null;
            ChangingFolders = true;
            Screen = Screen.Setup;
            Raise();
        }

        public void CancelFolderPicker()
        {
            if (Vault == null) return;
            Screen = Screen.Main;
            Raise();
        }

        private void OpenVault(string path)
        {
            ChangingFolders = false;
            FolderChoices = new List<string>();
            Vault = Session.OpenVault(Host, path);
            Vault.DeferPreviews = true;
            Host.VaultRoot = Vault.Root;
            Host.TeamMaterialDatabase = string.IsNullOrEmpty(Settings.TemplatesRelease) ? null :
                Vault.Full(Settings.TemplatesDir + "/" + Frc6147.Pdm.Core.Vault.Vault.TeamMaterials);
            if (_sw != null && Settings.SolidWorksYear > 0 && !string.IsNullOrEmpty(Settings.TemplatesDir) &&
                (Settings.Released || !string.IsNullOrEmpty(Settings.UpdateCaSha256)) &&
                string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("PDM_SETTINGS")))
            {
                try { SolidWorksSettings.Apply(Settings, Vault.Root, applyInSolidWorks: ApplyFileLocations); }
                catch (Exception ex) { Log.Error("Set SOLIDWORKS file locations", ex); }
            }
            try { Host.SyncMaterialCatalog(); }
            catch (Exception ex) { Log.Error("Load materials", ex); }
            Vault.OnlineChanged += on => Post(Raise);
            try { Rules = VaultRules.Load(Vault.Root); } catch (PdmException ex) { Log.Warn(ex.Message); }
            Screen = Screen.Main;
            WatchOpenDocs();
            StartLive();
            Raise();
            _ = AfterOpenAsync();
        }

        private void ApplyFileLocations(string[] paths, bool search)
        {
            var locations = new[]
            {
                swUserPreferenceStringValue_e.swFileLocationsDocumentTemplates,
                swUserPreferenceStringValue_e.swFileLocationsSheetFormat,
                swUserPreferenceStringValue_e.swFileLocationsMaterialDatabases,
                swUserPreferenceStringValue_e.swFileLocationsCustomPropertyFile
            };
            for (int i = 0; i < locations.Length; i++)
                _sw.SetUserPreferenceStringValue((int)locations[i], paths[i]);
            _sw.SetSearchFolders((int)swSearchFolderTypes_e.swDocumentType, paths[4]);
            _sw.SetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swFileLocationsBOMTemplates, paths[5]);
            _sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swUseFolderSearchRules, search);
        }

        private async Task AfterOpenAsync()
        {
            var vault = Vault;
            await RefreshAsync(true);
            if (Vault != vault) return;
            CheckVersion();
            try
            {
                // The server or the credential helper path may have moved with an update. Put it right.
                var moved = await vault.Exclusive(() => VaultSetup.FollowServerAsync(vault, CancellationToken.None), CancellationToken.None);
                var helper = await Vault.Git.RunAsync(Vault.Root, new[] { "config", "--local", "--get-all", "credential.helper" });
                if (!moved && !helper.Out.Contains(VaultSetup.HelperCommand(Vault.Profile))) await VaultSetup.ConfigureAsync(Vault, CancellationToken.None);
                if (moved) await RefreshAsync(true);
                await vault.Exclusive(async () =>
                {
                    var exclusions = await VaultSetup.DownloadExclusionsAsync(vault, CancellationToken.None);
                    await VaultSetup.WriteDownloadExclusionsAsync(vault, exclusions, CancellationToken.None);
                    return true;
                }, CancellationToken.None);
                if (OfflineQueue.Load(vault.Root).Entries.Count > 0 && vault.Online) await SendQueuedAsync();
                if (vault == Vault && vault.Online && await vault.HasIncomingAsync(CancellationToken.None))
                    await GetLatestAndLoadRules(vault, automatic: true);
                await Task.Delay(TimeSpan.FromMinutes(2));
                if (Vault != null && await Vault.Exclusive(() => VaultSetup.MaybePruneAsync(Vault, CancellationToken.None), CancellationToken.None))
                    Log.Info("Freed disk space with git lfs prune");
            }
            catch (Exception ex) { Log.Error("After open", ex); }
        }

        private void CheckVersion()
        {
            if (_warnedVersion || Rules == null || Rules.SwVersion <= 0) return;
            var year = Host.Year;
            if (year <= Rules.SwVersion) return;
            _warnedVersion = true;
            Show(MessageKind.Warning, "This PC has SOLIDWORKS " + year + ". The team uses " + Rules.SwVersion + ". Files you save here can't be opened in " +
                                      Rules.SwVersion + ". Ask an admin before you save anything.");
        }

        // ---------------- Live events and refresh ----------------

        private void StartLive()
        {
            StopLive();
            _events = new EventStream(Session.Portal, Session.LongHttp);
            _events.ConnectionChanged += on => Post(() =>
            {
                Raise();
                if (on) { SoonRefresh(true); if (Vault != null && OfflineQueue.Load(Vault.Root).Entries.Count > 0) _ = SendQueuedAsync(); }
            });
            _events.Received += e => Post(() => OnEvent(e));
            _events.Start();
            _refreshTimer.Start();
            _previewTimer.Start();
        }

        private void StopLive()
        {
            _events?.Stop();
            _events = null;
            _refreshTimer.Stop();
            _previewTimer.Stop();
        }

        private void OnEvent(PortalEvent e)
        {
            if (!string.Equals(e.Repo, Settings.Repo, StringComparison.OrdinalIgnoreCase)) return;
            SoonRefresh(e.Type == "push");
        }

        public void SoonRefresh(bool fetch)
        {
            _soonFetch |= fetch;
            _soonTimer.Stop();
            _soonTimer.Start();
        }

        public void SoonRefreshLocal() => SoonRefresh(false);

        private async Task RefreshIncomingAsync()
        {
            var vault = Vault;
            if (vault == null || Busy || PaneActionInProgress?.Invoke() == true || Screen != Screen.Main) return;
            try { await RefreshAsync(true); }
            catch (Exception ex) { Log.Error("Refresh team changes", ex); return; }
            if (Vault != vault || Busy || PaneActionInProgress?.Invoke() == true || Status?.Online != true ||
                !await vault.HasIncomingAsync(CancellationToken.None))
                return;
            await GetLatestAndLoadRules(vault, automatic: true);
        }

        private async Task GetLatestAndLoadRules(Vault vault, bool automatic)
        {
            var error = await Run(automatic ? "Getting team changes" : "Getting the latest files",
                (p, ct) => vault.GetLatestAsync(p, ct, automatic));
            if (error == null && vault == Vault)
            {
                try
                {
                    Rules = VaultRules.Load(vault.Root);
                    Host.SyncMaterialCatalog();
                }
                catch (PdmException ex) { Show(MessageKind.Error, ex.Message); }
                Raise();
            }
        }

        public async Task RefreshAsync(bool fetch)
        {
            if (_closed || Vault == null || Busy) return;
            try
            {
                var vault = Vault;
                var previous = Status;
                var status = await vault.StatusAsync(fetch, CancellationToken.None);
                if (vault != Vault) return;
                Status = status;
                if (fetch && status.Online)
                {
                    try { IsAdmin = (await vault.Portal.MeAsync(CancellationToken.None))?.Admin == true; }
                    catch (PdmException ex) { Log.Warn("Check permissions: " + ex.Message); }
                    if (vault != Vault) return;
                }
                if (status.Online && previous != null)
                {
                    var lost = previous.Files.Values.Where(f => f.LockMine && status.Get(f.Path)?.LockMine != true).Select(f => f.Path);
                    vault.FixReadOnly(lost, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                }
                var open = new HashSet<string>(Host.OpenDocs().Keys.Select(vault.ToVault), StringComparer.OrdinalIgnoreCase);
                var folders = ProfileState.Load(vault.DataDir).Folders;
                Notices = status.Files.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(f => f.Notice(open.Contains(f.Path), Rules, folders, _noticeTime())).Where(n => n != null).ToList();
                if (Status.Problem != null) Log.Warn("Refresh: " + Status.Problem);
            }
            catch (SignInNeededException) { SignOut(); return; }
            // A refresh that was running when SOLIDWORKS closed.
            catch (ObjectDisposedException) when (_closed) { return; }
            catch (Exception ex) { Log.Error("Refresh", ex); }
            Raise();
        }

        private async Task FlushPreviewsAsync()
        {
            var vault = Vault;
            if (vault == null || !vault.Online || Busy) return;
            try { if (ResumeCadRelease != null) await ResumeCadRelease(); }
            catch (Exception ex) { Log.Error("Resume CAD release", ex); }
            if (Vault != vault || Busy || _flushingPreviews) return;
            _flushingPreviews = true;
            try
            {
                if (BackgroundCadWork != null) await BackgroundCadWork();
                if (Vault == vault && !Busy)
                    await vault.BackgroundTransferAsync(ct => new PreviewQueue(vault.DataDir).FlushAsync(Session.Portal, ct), CancellationToken.None);
            }
            catch (Exception ex) { Log.Info("Previews later: " + ex.Message); }
            finally { _flushingPreviews = false; }
        }

        // ---------------- Actions ----------------

        // Runs one job with progress in the pane. Returns the error text, or null when it went fine.
        private async Task<string> Run(string text, Func<IProgress<OpProgress>, CancellationToken, Task<ActionResult>> job, bool refresh = true)
        {
            if (Busy) return "Wait for the current job to finish.";
            Busy = true;
            Progress = new OpProgress(text);
            Message = null;
            Raise();
            var progress = new Progress<OpProgress>(p => { Progress = p; Raise(); });
            string error = null;
            try
            {
                var r = await Task.Run(() => job(progress, CancellationToken.None));
                if (r != null)
                {
                    ShowResult(r);
                    if (!r.Ok) error = string.Join("\n", r.Problems.Concat(r.OutOfDate.Count > 0 ? new[] { "Get latest first." } : new string[0])
                        .Concat(r.Unsaved.Count > 0 && r.Message != null ? new[] { r.Message } : new string[0]));
                }
            }
            catch (SignInNeededException ex) { error = ex.Message; Busy = false; SignOut(); Show(MessageKind.Error, ex.Message); return error; }
            catch (PdmException ex) { error = ex.Message; Show(MessageKind.Error, ex.Message); Log.Warn(text + ": " + ex.Message); }
            catch (Exception ex) { error = "Something went wrong. Details are in the log."; Show(MessageKind.Error, error); Log.Error(text, ex); }
            finally
            {
                Busy = false;
                Progress = null;
            }
            if (refresh && Vault != null) await RefreshAsync(false);
            Raise();
            return error;
        }

        private void ShowResult(ActionResult r)
        {
            if (r.OutOfDate.Count > 0)
            {
                Message = new PaneMessage
                {
                    Kind = MessageKind.Warning,
                    Text = string.Join(", ", r.OutOfDate.Select(VaultPaths.FileName)) + " has a newer version on the server. Get latest first, then check out.",
                    ActionText = "Get latest",
                    Action = () => _ = GetLatestAsync(),
                };
                return;
            }
            var lines = new List<string>();
            lines.AddRange(r.Problems);
            if (r.Unsaved.Count > 0 && r.Message != null) lines.Add(r.Message);
            var kind = lines.Count > 0 ? (r.Unsaved.Count > 0 && r.Problems.Count == 0 ? MessageKind.Warning : MessageKind.Error)
                : r.Queued ? MessageKind.Info : MessageKind.Success;
            if (lines.Count == 0 && r.Message != null) lines.Add(r.Message);
            lines.AddRange(r.Notes);
            if (lines.Count > 0) Show(kind, string.Join("\n", lines.Distinct()));
        }

        public void Show(MessageKind kind, string text, string actionText = null, Action action = null)
        {
            Message = new PaneMessage { Kind = kind, Text = text, ActionText = actionText, Action = action };
            Raise();
            if (kind == MessageKind.Success)
            {
                var shown = Message;
                var t = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (s, e) =>
                {
                    ((DispatcherTimer)s).Stop();
                    if (Message == shown) { Message = null; Raise(); }
                }, Ui);
                t.Start();
            }
        }

        public void CloseMessage() { Message = null; Raise(); }

        public Task GetLatestAsync() => GetLatestAndLoadRules(Vault, automatic: false);

        // From the pane, the first file opens in SOLIDWORKS after it is checked out: you check out to work on it.
        // The "Check out?" question passes openAfter false, because that file is already open.
        public async Task CheckOutAsync(IList<string> paths, bool openAfter = true)
        {
            var err = await Run("Checking out", (p, ct) => Vault.CheckOutAsync(paths, p, ct));
            ResetWatches();
            var first = paths.FirstOrDefault();
            if (err == null && openAfter && first != null && VaultPaths.IsCad(first) && Status?.Get(first)?.LockMine == true)
                OpenFile(first);
        }

        public async Task UndoAsync(IList<string> paths)
        {
            await Run("Undoing the check out", (p, ct) => Vault.UndoCheckOutAsync(paths, p, ct));
            ResetWatches();
        }

        private void ResetWatches()
        {
            foreach (var w in _docs.Values) w.Reset();
        }

        public Task DownloadAsync(IList<string> paths) => Run("Downloading", (p, ct) => Vault.DownloadAsync(paths, p, ct));

        public async Task SendQueuedAsync()
        {
            if (Busy || PaneActionInProgress?.Invoke() == true) return;
            var error = await Run("Sending your saved check ins", (p, ct) => Vault.SendQueuedAsync(p, ct));
            if (error == null && Online && !_previewRetryScheduled) _ = FlushPreviewsSoon();
        }

        public async Task<string> CheckInAsync(CheckInRequest req)
        {
            var err = await Run("Checking in", (p, ct) => Vault.CheckInAsync(req, p, ct));
            ResetWatches();
            if (err == null && Online && !_previewRetryScheduled) _ = FlushPreviewsSoon();
            return err;
        }

        // The portal indexes a check in within a second or two. Try the previews a few times.
        private async Task FlushPreviewsSoon()
        {
            _previewRetryScheduled = true;
            try
            {
                foreach (var wait in new[] { 2, 5, 15 })
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait));
                    if (Vault == null || !Vault.Online) return;
                    await FlushPreviewsAsync();
                    if (Vault == null || new PreviewQueue(Vault.DataDir).Pending().Count == 0) return;
                }
            }
            catch (Exception ex) { Log.Info("Previews later: " + ex.Message); }
            finally { _previewRetryScheduled = false; }
        }

        // Files that could go in a check in: mine, new or changed.
        public List<FileStatus> CheckInCandidates() =>
            Status?.Files.Values.Where(f => !f.NotOnThisPc &&
                    (f.Kind == StatusKind.CheckedOutByMe || f.Kind == StatusKind.New || f.Kind == StatusKind.Modified))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList() ?? new List<FileStatus>();

        // Children of an assembly that live in the vault, for "include children".
        public List<string> ChildrenInVault(string vaultPath)
        {
            try
            {
                return Host.Dependencies(Vault.Full(vaultPath)).Select(Vault.ToVault).Where(p => p != null && Vault.IsLockable(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) { Log.Error("Children", ex); return new List<string>(); }
        }

        public void OpenFile(string vaultPath)
        {
            try { Host.Open(Vault.Full(vaultPath)); }
            catch (PdmException ex) { Show(MessageKind.Error, ex.Message); }
        }

        public void OpenFolder(string vaultPath)
        {
            var full = Vault.Full(vaultPath);
            var arg = File.Exists(full) ? "/select,\"" + full + "\"" : "\"" + (Directory.Exists(full) ? full : Vault.Root) + "\"";
            System.Diagnostics.Process.Start("explorer.exe", arg);
        }

        public void OpenInPortal(long fileId) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Settings.PortalUrl.TrimEnd('/') + "/files/" + fileId) { UseShellExecute = true });

        // ---------------- SOLIDWORKS documents and guards ----------------

        public void WatchOpenDocs()
        {
            if (!(_sw.GetDocuments() is object[] docs)) return;
            foreach (var d in docs.OfType<ModelDoc2>()) Watch(d);
        }

        public void Watch(ModelDoc2 doc)
        {
            if (doc == null || _docs.ContainsKey(doc)) return;
            _docs[doc] = new DocWatch(this, doc);
        }

        public void Forget(DocWatch w) => _docs.Remove(w.Doc);

        public void DetachAll()
        {
            foreach (var w in _docs.Values.ToList()) w.Detach();
            _docs.Clear();
            StopLive();
        }

        // A student edited a vault file they have not checked out. Offer to check it out.
        public void OfferCheckOut(string fullPath, DocWatch w, bool readOnly)
        {
            if (Vault == null || string.IsNullOrEmpty(fullPath)) { w.Reset(); return; }
            var vp = Vault.ToVault(fullPath);
            if (vp == null || !Vault.IsLockable(vp)) return;
            var name = Path.GetFileName(fullPath);
            var st = Status?.Get(vp);
            // New files and your own check outs are fine. Look again on the next edit in case that changes.
            if (!readOnly && (st == null || !st.Tracked || st.LockMine)) { w.Reset(); return; }
            if (st?.Lock != null && !st.LockMine)
            {
                Ask.Tell(name + " is checked out by " + st.Lock.Owner,
                    st.Lock.Owner + " has " + name + " checked out " + TimeWords.Since(st.Lock.LockedAt) +
                    ". You can look and try things, but you can't save changes to it. Ask " + st.Lock.Owner + " to check it in first.");
                return;
            }
            if (!Ask.Show("Check out " + name + "?", readOnly
                    ? name + " is read-only because it is not checked out. Check it out now so you can save your changes."
                    : name + " is not checked out, so you can't check in your changes. Check it out now to keep working on it.",
                    "Check out")) return;
            _ = CheckOutAsync(new[] { vp }, openAfter: false);
        }

        // A component was added to an assembly. Warn when the assembly is in the vault and the part is not.
        public void CheckInsertedComponent(string asmPath, string compPath)
        {
            if (Vault == null || string.IsNullOrEmpty(asmPath) || string.IsNullOrEmpty(compPath)) return;
            if (Vault.ToVault(asmPath) == null || Vault.ToVault(compPath) != null || compPath.Contains("^")) return;
            Ask.Tell("This part is not in the vault",
                Path.GetFileName(compPath) + " is outside the vault (" + Path.GetDirectoryName(compPath) + "). " +
                "Nobody else can open your assembly while it uses files from outside the vault. Copy the file into the vault, " +
                "then put that copy in your assembly instead.");
        }

        // The file behind a right-click in the FeatureManager tree: the selected component, or the document itself.
        public string PathFromSelection()
        {
            if (!(_sw.ActiveDoc is ModelDoc2 doc)) return null;
            var sel = doc.SelectionManager as SelectionMgr;
            if (sel != null && sel.GetSelectedObjectCount2(-1) > 0 && sel.GetSelectedObjectsComponent4(1, -1) is Component2 comp)
                return comp.GetPathName();
            return doc.GetPathName();
        }

        public void Dispose()
        {
            _closed = true;
            DetachAll();
            Session.Dispose();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core.Git;

namespace Frc6147.Pdm.Core.Vault
{
    // First time setup and the folder picker. Safe to run again on an existing clone: it repairs the settings.
    public static class VaultSetup
    {
        public const string ZeroSha = "0000000000000000000000000000000000000000";

        // C:\6147 Vault when we can write there, else the profile folder. Second value says why.
        public static (string Path, string Note) ChoosePath(PdmSettings s)
        {
            var main = PdmPaths.Expand(s.VaultPath);
            var fallback = PdmPaths.Expand(s.VaultFallback);
            if (Vault.IsClone(main)) return (main, null);
            if (CanWrite(main)) return (main, null);
            return (fallback, "This PC does not let you make " + main + ", so the vault goes in " + fallback + ".");
        }

        public static bool CanWrite(string folder)
        {
            var made = false;
            try
            {
                if (!Directory.Exists(folder)) { Directory.CreateDirectory(folder); made = true; }
                var probe = Path.Combine(folder, ".pdm-write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
            finally
            {
                if (made) try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); } catch { }
            }
        }

        // The credential helper as git runs it: through its shell, with the path in single quotes.
        public static string HelperCommand(string profile, string pdmExe = null)
        {
            var exe = (pdmExe ?? PdmPaths.PdmExe).Replace('\\', '/');
            return "!'" + exe.Replace("'", "'\\''") + "' --profile '" + profile.Replace("'", "") + "' credential";
        }

        public static async Task<Vault> CloneAsync(Vault v, IList<string> folders, IProgress<OpProgress> progress, CancellationToken ct)
        {
            var root = v.Root;
            if (Vault.IsClone(root))
            {
                var url = await v.Git.RunAsync(root, new[] { "config", "--get", "remote.origin.url" }, ct).ConfigureAwait(false);
                if (!SameUrl(url.Out.Trim(), v.Settings.RepoUrl) && !IsMovedServer(url.Out.Trim(), v.Settings.RepoUrl))
                    throw new PdmException(root + " holds a different vault (" + url.Out.Trim() + "). Move it away first.");
                await FollowServerAsync(v, ct).ConfigureAwait(false);
                progress?.Report(new OpProgress("Checking your vault settings"));
            }
            else
            {
                if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                    throw new PdmException(root + " already has files in it. Move them out first, then try again.");
                Directory.CreateDirectory(Path.GetDirectoryName(root.TrimEnd('\\')) ?? root);
                progress?.Report(new OpProgress("Getting the file list"));
                var opt = new GitOptions { OnErrLine = l => { var t = ProgressWords.FromGit(l); if (t != null) progress?.Report(new OpProgress(t)); } };
                opt.Env["GIT_LFS_SKIP_SMUDGE"] = "1";
                var parent = Path.GetDirectoryName(root.TrimEnd('\\'));
                var r = await v.Git.RunAsync(parent, new[]
                {
                    "-c", "credential.helper=", "-c", "credential.helper=" + HelperCommand(v.Profile),
                    "clone", "--progress", "--branch", v.Settings.Branch, v.Settings.RepoUrl, root,
                }, ct, opt).ConfigureAwait(false);
                if (!r.Ok)
                {
                    try { if (Directory.Exists(root) && !Vault.IsClone(root)) Directory.Delete(root, true); } catch { }
                    throw new GitException(new[] { "clone" }, r);
                }
            }
            await ConfigureAsync(v, ct).ConfigureAwait(false);
            // No folder list means the student picks folders next; nothing downloads yet.
            if (folders != null) await SetFoldersAsync(v, folders, progress, ct).ConfigureAwait(false);
            var state = ProfileState.Load(v.DataDir);
            state.VaultPath = root;
            if (folders != null) state.Folders = folders.ToList();
            state.Save(v.DataDir);
            v.SetOnline(true);
            Log.Info("Vault ready at " + root);
            return v;
        }

        private static bool SameUrl(string a, string b) =>
            string.Equals(a.TrimEnd('/').Replace(".git", ""), b.TrimEnd('/').Replace(".git", ""), StringComparison.OrdinalIgnoreCase);

        // True when a clone points at the same vault on an old server address.
        public static bool IsMovedServer(string current, string wanted)
        {
            if (!Uri.TryCreate(current?.Trim(), UriKind.Absolute, out var a) || !Uri.TryCreate(wanted, UriKind.Absolute, out var b))
                return false;
            string RepoPath(Uri u) => u.AbsolutePath.TrimEnd('/').Replace(".git", "");
            var sameServer = string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Authority, b.Authority, StringComparison.OrdinalIgnoreCase);
            return !sameServer && RepoPath(a).Length > 1 && string.Equals(RepoPath(a), RepoPath(b), StringComparison.OrdinalIgnoreCase);
        }

        // Points the clone at the current server address after the server moved. Returns true if it changed.
        public static async Task<bool> FollowServerAsync(Vault v, CancellationToken ct)
        {
            var r = await v.Git.RunAsync(v.Root, new[] { "config", "--get", "remote.origin.url" }, ct).ConfigureAwait(false);
            var current = r.Out.Trim();
            if (!IsMovedServer(current, v.Settings.RepoUrl)) return false;
            await v.GCheck(ct, "remote", "set-url", "origin", v.Settings.RepoUrl).ConfigureAwait(false);
            await v.G(ct, "config", "--local", "--unset", "lfs." + current + "/info/lfs.locksverify").ConfigureAwait(false);
            await ConfigureAsync(v, ct).ConfigureAwait(false);
            Log.Info("The server moved. The vault now uses " + v.Settings.RepoUrl);
            return true;
        }

        // The clone's own settings (DESIGN.md section 11).
        public static async Task ConfigureAsync(Vault v, CancellationToken ct)
        {
            var s = v.Settings;
            async Task Set(string key, string value) => await v.GCheck(ct, "config", "--local", key, value).ConfigureAwait(false);
            await v.GCheck(ct, "lfs", "install", "--local", "--force").ConfigureAwait(false);
            await Set("lfs.concurrenttransfers", s.LfsConcurrentTransfers.ToString()).ConfigureAwait(false);
            await Set("lfs.transfer.maxretries", s.LfsMaxRetries.ToString()).ConfigureAwait(false);
            await Set("lfs.fetchrecentrefsdays", "0").ConfigureAwait(false);
            await Set("lfs.fetchrecentcommitsdays", "0").ConfigureAwait(false);
            await Set("lfs.fetchrecentalways", "false").ConfigureAwait(false);
            await Set("lfs.pruneoffsetdays", "0").ConfigureAwait(false);
            await Set("lfs." + s.RepoUrl + "/info/lfs.locksverify", "true").ConfigureAwait(false);
            await Set("lfs.setlockablereadonly", "true").ConfigureAwait(false);
            await Set("core.autocrlf", "false").ConfigureAwait(false);
            await Set("core.longpaths", "true").ConfigureAwait(false);
            await Set("pull.ff", "only").ConfigureAwait(false);
            await Set("rebase.autoStash", "true").ConfigureAwait(false);
            await v.G(ct, "config", "--local", "--unset-all", "credential.helper").ConfigureAwait(false);
            await v.GCheck(ct, "config", "--local", "--add", "credential.helper", "").ConfigureAwait(false);
            await v.GCheck(ct, "config", "--local", "--add", "credential.helper", HelperCommand(v.Profile)).ConfigureAwait(false);
            var t = v.Auth.Current;
            if (t != null)
            {
                await Set("user.name", t.DisplayName).ConfigureAwait(false);
                await Set("user.email", t.Login + "@" + s.UserEmailDomain).ConfigureAwait(false);
            }
            // A new clone's lockable files start writable. This makes them read-only once.
            await v.GCheck(ct, "lfs", "post-checkout", ZeroSha, "HEAD", "1").ConfigureAwait(false);
        }

        // Which folders download. Empty means all of them.
        public static async Task SetFoldersAsync(Vault v, IList<string> folders, IProgress<OpProgress> progress, CancellationToken ct)
        {
            var include = VaultPaths.FetchInclude(folders ?? new List<string>());
            if (include.Length > 0 && !string.IsNullOrEmpty(v.Settings.TemplatesDir))
                include = VaultPaths.FetchInclude((folders ?? new List<string>()).Concat(new[] { v.Settings.TemplatesDir })
                    .Distinct(StringComparer.OrdinalIgnoreCase));
            await v.G(ct, "config", "--local", "--unset-all", "lfs.fetchexclude").ConfigureAwait(false);
            if (include.Length == 0) await v.G(ct, "config", "--local", "--unset", "lfs.fetchinclude").ConfigureAwait(false);
            else await v.GCheck(ct, "config", "--local", "lfs.fetchinclude", include).ConfigureAwait(false);
            progress?.Report(new OpProgress("Downloading files"));
            var r = await v.LfsWithProgress(ct, progress, "Downloading", "lfs", "pull").ConfigureAwait(false);
            if (!r.Ok) throw new GitException(new[] { "lfs" }, r);
            await v.UpdateTemplatesAsync(ct).ConfigureAwait(false);
            var state = ProfileState.Load(v.DataDir);
            state.Folders = folders?.ToList() ?? new List<string>();
            if (state.VaultPath == null) state.VaultPath = v.Root;
            state.Save(v.DataDir);
        }

        public static async Task<List<string>> DownloadExclusionsAsync(Vault v, CancellationToken ct)
        {
            var exclude = await v.G(ct, "config", "--local", "--get", "lfs.fetchexclude").ConfigureAwait(false);
            var include = await v.G(ct, "config", "--local", "--get", "lfs.fetchinclude").ConfigureAwait(false);
            if (!include.Ok || string.IsNullOrWhiteSpace(include.Out))
                return VaultPaths.FoldersFromFetchInclude(exclude.Ok ? exclude.Out.Trim() : "");
            var old = VaultPaths.FoldersFromFetchInclude(include.Out.Trim());
            var choices = await FolderChoicesAsync(v, ct).ConfigureAwait(false);
            return choices.Where(path => !old.Any(p => Under(path, p) || Under(p, path)))
                .Where(path => !string.IsNullOrEmpty(v.Settings.TemplatesDir) ? !Under(v.Settings.TemplatesDir, path) : true)
                .ToList();
        }

        internal static bool Under(string path, string parent) => path.Equals(parent, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);

        public static async Task WriteDownloadExclusionsAsync(Vault v, IList<string> exclusions, CancellationToken ct)
        {
            var patterns = VaultPaths.FetchInclude(exclusions.Where(path => string.IsNullOrEmpty(v.Settings.TemplatesDir) ||
                !Under(v.Settings.TemplatesDir, path)));
            if (patterns.Length == 0) await v.G(ct, "config", "--local", "--unset-all", "lfs.fetchexclude").ConfigureAwait(false);
            else await v.GCheck(ct, "config", "--local", "lfs.fetchexclude", patterns).ConfigureAwait(false);
            await v.G(ct, "config", "--local", "--unset-all", "lfs.fetchinclude").ConfigureAwait(false);
        }

        public static async Task SetDownloadExclusionsAsync(Vault v, IList<string> exclusions, IProgress<OpProgress> progress, CancellationToken ct)
        {
            await WriteDownloadExclusionsAsync(v, exclusions, ct).ConfigureAwait(false);
            var result = await v.LfsWithProgress(ct, progress, "Downloading", "lfs", "pull").ConfigureAwait(false);
            if (!result.Ok) throw new GitException(new[] { "lfs", "pull" }, result);
            var state = ProfileState.Load(v.DataDir);
            state.Folders.Clear();
            state.Save(v.DataDir);
        }

        public static async Task<List<string>> PickedFoldersAsync(Vault v, CancellationToken ct)
        {
            var r = await v.G(ct, "config", "--local", "--get", "lfs.fetchinclude").ConfigureAwait(false);
            var folders = VaultPaths.FoldersFromFetchInclude(r.Ok ? r.Out.Trim() : "");
            folders.RemoveAll(folder => string.Equals(folder, v.Settings.TemplatesDir, StringComparison.OrdinalIgnoreCase));
            return folders;
        }

        // Folders a student can pick from: the top two levels that hold files.
        public static async Task<List<string>> FolderChoicesAsync(Vault v, CancellationToken ct)
        {
            var r = await v.GCheck(ct, "ls-tree", "-r", "-d", "--name-only", "-z", "HEAD").ConfigureAwait(false);
            return r.Out.Split('\0').Where(d => d.Length > 0 && !d.StartsWith(".") && d.Count(c => c == '/') <= 1)
                .Where(d => string.IsNullOrEmpty(v.Settings.TemplatesDir) ||
                    (!d.Equals(v.Settings.TemplatesDir, StringComparison.OrdinalIgnoreCase) &&
                     !d.StartsWith(v.Settings.TemplatesDir + "/", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // git lfs prune when the last one is older than LfsPruneDays. Frees disk space from old versions.
        public static async Task<bool> MaybePruneAsync(Vault v, CancellationToken ct)
        {
            var state = ProfileState.Load(v.DataDir);
            if (state.LastPrune != null && state.LastPrune > DateTimeOffset.UtcNow.AddDays(-v.Settings.LfsPruneDays)) return false;
            var r = await v.G(ct, "lfs", "prune").ConfigureAwait(false);
            if (!r.Ok) { Log.Warn("Prune: " + r.Err.Trim()); return false; }
            state.LastPrune = DateTimeOffset.UtcNow;
            state.Save(v.DataDir);
            return true;
        }
    }
}

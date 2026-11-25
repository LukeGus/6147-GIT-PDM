using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed partial class Vault
    {
        public static string HistoricalReference(string storedPath, string vaultRoot, IEnumerable<string> files)
        {
            var stored = storedPath.Replace('\\', '/');
            var exact = VaultPaths.ToVault(vaultRoot, storedPath);
            var matches = files.Where(f => (exact != null && f.Equals(exact, StringComparison.OrdinalIgnoreCase)) ||
                stored.EndsWith("/" + f, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (matches.Count != 1) throw new PdmException("History could not match the saved reference " + storedPath + " to one vault file.");
            return matches[0];
        }

        public string CheckedCadPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !VaultPaths.IsCad(path) || path.Split('/').Any(p => p.Length == 0 ||
                p.StartsWith(".") || p.EndsWith(" ") || p.EndsWith(".") || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new PdmException("Invalid vault file name.");
            var full = Full(path);
            if (ToVault(full) != path) throw new PdmException("This file is outside the vault.");
            return full;
        }

        public Task<ActionResult> DeleteAsync(string path, string comment, CancellationToken ct) =>
            DeleteAsync(new[] { path }, comment, ct);

        public Task<ActionResult> DeleteAsync(IReadOnlyList<string> paths, string comment, CancellationToken ct) => Exclusive(async () =>
        {
            if (paths.Count == 0) throw new PdmException("There are no CAD files to delete.");
            if (string.IsNullOrWhiteSpace(comment)) throw new PdmException("Enter a reason for deleting the file.");
            var status = await StatusAsync(true, ct).ConfigureAwait(false);
            var files = paths.Select(status.Get).ToArray();
            if (!status.Online || files.Any(file => file == null || !file.LockMine || file.Modified || file.OutOfDate || file.DeletedOnServer ||
                file.PortalState == "Released")) throw new PdmException("Get latest and check in any edits before deleting these files.");
            foreach (var path in paths) CheckedCadPath(path);
            var args = paths.Concat(paths.Select(VaultPaths.MetaFor).Where(meta => File.Exists(Full(meta)))).ToList();
            var changed = await Git.CheckAsync(Root, new[] { "status", "--porcelain", "--" }.Concat(args), ct).ConfigureAwait(false);
            if (changed.Out.Length > 0) throw new PdmException("Check in edits to this file and its data card first.");
            await Git.CheckAsync(Root, new[] { "rm", "--" }.Concat(args), ct).ConfigureAwait(false);
            var commit = await Git.RunAsync(Root, new[] { "commit", "--only", "--quiet", "-m", comment, "--" }.Concat(args), ct).ConfigureAwait(false);
            if (!commit.Ok)
            {
                await Git.CheckAsync(Root, new[] { "restore", "--source=HEAD", "--staged", "--worktree", "--" }.Concat(args), ct).ConfigureAwait(false);
                throw new PdmException("Could not record the deletion. The files have been restored.");
            }
            var queue = OfflineQueue.Load(Root);
            var entry = new OfflineQueue.Entry { Files = paths.ToList(), Comment = comment,
                Commit = (await GCheck(ct, "rev-parse", "HEAD").ConfigureAwait(false)).Out.Trim(), At = DateTimeOffset.UtcNow,
                ExpectedLocks = files.ToDictionary(f => f.Path, f => f.Lock.Id, StringComparer.OrdinalIgnoreCase) };
            foreach (var number in files.Where(file => file.PortalState == "Revising" && !string.IsNullOrEmpty(file.Number))
                .Select(file => file.Number).Distinct()) entry.PushOptions.Add("pdm-revise=" + number);
            queue.Entries.Add(entry);
            queue.Save(Root);
            return await SendAsync(null, ct).ConfigureAwait(false);
        }, ct);

        public Task<ActionResult> RestoreDeletedAsync(IReadOnlyList<string> paths, string commit, string comment, CancellationToken ct) => Exclusive(async () =>
        {
            if (paths.Count == 0 || !Regex.IsMatch(commit ?? "", @"\A[a-f0-9]{40}\z") || string.IsNullOrWhiteSpace(comment))
                throw new PdmException("Pick a saved deletion to restore.");
            if (!await FetchAsync(ct).ConfigureAwait(false)) throw new PdmException("Connect to the server to restore deleted files.");
            var incoming = new HashSet<string>(await IncomingAsync(ct).ConfigureAwait(false), StringComparer.OrdinalIgnoreCase);
            var args = new List<string>();
            foreach (var path in paths)
            {
                CheckedCadPath(path);
                foreach (var item in new[] { path, VaultPaths.MetaFor(path) })
                {
                    if (incoming.Contains(item) || File.Exists(Full(item)) || Directory.Exists(Full(item)) ||
                        (await G(ct, "cat-file", "-e", "HEAD:" + item).ConfigureAwait(false)).Ok)
                        throw new PdmException("A file already uses this name or has a newer version: " + item);
                    if ((await G(ct, "cat-file", "-e", commit + ":" + item).ConfigureAwait(false)).Ok) args.Add(item);
                }
                if (!args.Contains(path)) throw new PdmException("The saved version is missing " + path + ".");
            }
            try
            {
                await Git.CheckAsync(Root, new[] { "restore", "--source=" + commit, "--staged", "--worktree", "--" }.Concat(args), ct).ConfigureAwait(false);
                if (paths.Any(path => VaultPaths.IsLfsPointer(Full(path)))) throw new PdmException("Could not download the saved CAD files.");
                await Git.CheckAsync(Root, new[] { "commit", "--only", "--quiet", "-m", comment, "--" }.Concat(args), ct).ConfigureAwait(false);
            }
            catch
            {
                await Git.CheckAsync(Root, new[] { "restore", "--source=HEAD", "--staged", "--worktree", "--" }.Concat(args), CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            var queue = OfflineQueue.Load(Root);
            queue.Entries.Add(new OfflineQueue.Entry { Files = paths.ToList(), Comment = comment, At = DateTimeOffset.UtcNow,
                ExpectedLocks = new Dictionary<string, string>(),
                Commit = (await GCheck(ct, "rev-parse", "HEAD").ConfigureAwait(false)).Out.Trim() });
            queue.Save(Root);
            var result = await SendAsync(null, ct).ConfigureAwait(false);
            if (result.Ok && !result.Queued) FixReadOnly(paths, result.Notes);
            return result;
        }, ct);

        // Materialize the exact LFS object named in the historical tree, including children outside picked folders.
        public async Task<string> SnapshotAsync(string commit, string top, CancellationToken ct)
        {
            if (!Regex.IsMatch(commit ?? "", "^[a-f0-9]{40}$")) throw new PdmException("Invalid version.");
            if (!(await G(ct, "cat-file", "-e", commit + "^{commit}").ConfigureAwait(false)).Ok
                && !await FetchAsync(ct).ConfigureAwait(false))
                throw new PdmException("Connect to the server to open history.");
            var env = await GCheck(ct, "lfs", "env").ConfigureAwait(false);
            var media = env.Out.Split('\n').First(l => l.StartsWith("LocalMediaDir=", StringComparison.Ordinal)).Substring(14).TrimEnd();
            var root = Path.Combine(Path.GetTempPath(), "6147 PDM", "history", Guid.NewGuid().ToString("N"));
            var reader = Host as ICadDependencyReader;
            var files = reader == null ? null : (await GCheck(ct, "ls-tree", "-r", "--name-only", "-z", commit).ConfigureAwait(false))
                .Out.Split('\0').Where(VaultPaths.IsCad).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next = new Queue<string>();
            next.Enqueue(top);
            while (next.Count > 0)
            {
                var path = next.Dequeue();
                CheckedCadPath(path);
                if (!seen.Add(path)) continue;
                var pointer = await GCheck(ct, "show", commit + ":" + path).ConfigureAwait(false);
                var match = Regex.Match(pointer.Out, @"(?m)^oid sha256:([a-f0-9]{64})\s*$");
                if (!match.Success) throw new PdmException("No saved CAD content for " + path + ".");
                var oid = match.Groups[1].Value;
                var source = Path.Combine(media, oid.Substring(0, 2), oid.Substring(2, 2), oid);
                if (!File.Exists(source))
                    await GCheck(ct, "lfs", "fetch", "--include", path, "--exclude", "", "origin", commit).ConfigureAwait(false);
                var target = VaultPaths.ToFull(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(source, target);
                new FileInfo(target).IsReadOnly = true;
                if (reader != null)
                    foreach (var dependency in reader.StoredReferences(target).Where(VaultPaths.IsCad))
                        next.Enqueue(HistoricalReference(dependency, Root, files));
                if (VaultPaths.Kind(path) == "part") continue;
                var meta = await GCheck(ct, "show", commit + ":" + VaultPaths.MetaFor(path)).ConfigureAwait(false);
                using (var doc = JsonDocument.Parse(meta.Out))
                    foreach (var child in doc.RootElement.GetProperty("references").EnumerateArray())
                        next.Enqueue(child.GetProperty("path").GetString());
            }
            return VaultPaths.ToFull(root, top);
        }
    }
}

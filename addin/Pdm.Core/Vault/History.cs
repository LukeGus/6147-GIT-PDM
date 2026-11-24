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

        public Task<ActionResult> DeleteAsync(string path, string comment, CancellationToken ct) => Exclusive(async () =>
        {
            CheckedCadPath(path);
            if (string.IsNullOrWhiteSpace(comment)) throw new PdmException("Enter a reason for deleting the file.");
            var status = await StatusAsync(true, ct).ConfigureAwait(false);
            var file = status.Get(path);
            if (!status.Online || file == null || !file.LockMine || file.Modified || file.OutOfDate || file.DeletedOnServer ||
                file.PortalState == "Released") throw new PdmException("Get latest and check in any edits before deleting this file.");
            var meta = VaultPaths.MetaFor(path);
            var changed = await GCheck(ct, "status", "--porcelain", "--", path, meta).ConfigureAwait(false);
            if (changed.Out.Length > 0) throw new PdmException("Check in edits to this file and its data card first.");
            var args = new List<string> { path };
            if (File.Exists(Full(meta))) args.Add(meta);
            await Git.CheckAsync(Root, new[] { "rm", "--" }.Concat(args), ct).ConfigureAwait(false);
            var commit = await Git.RunAsync(Root, new[] { "commit", "--only", "--quiet", "-m", comment, "--" }.Concat(args), ct).ConfigureAwait(false);
            if (!commit.Ok)
            {
                await Git.CheckAsync(Root, new[] { "restore", "--source=HEAD", "--staged", "--worktree", "--" }.Concat(args), ct).ConfigureAwait(false);
                throw new PdmException("Could not record the deletion. The files have been restored.");
            }
            var queue = OfflineQueue.Load(Root);
            var entry = new OfflineQueue.Entry { Files = new List<string> { path }, Comment = comment,
                Commit = (await GCheck(ct, "rev-parse", "HEAD").ConfigureAwait(false)).Out.Trim(), At = DateTimeOffset.UtcNow };
            if (file.PortalState == "Revising" && !string.IsNullOrEmpty(file.Number))
                entry.PushOptions.Add("pdm-revise=" + file.Number);
            queue.Entries.Add(entry);
            queue.Save(Root);
            return await SendAsync(null, ct).ConfigureAwait(false);
        }, ct);

        // Materialize the exact LFS object named in the historical tree, including children outside picked folders.
        public async Task<string> SnapshotAsync(string commit, string top, CancellationToken ct)
        {
            if (!Regex.IsMatch(commit ?? "", "^[a-f0-9]{40}$")) throw new PdmException("Invalid version.");
            if (!await FetchAsync(ct).ConfigureAwait(false)) throw new PdmException("Connect to the server to open history.");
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

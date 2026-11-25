using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Core.Vault
{
    // Check ins made while the server was out of reach. The commit is already made; it waits to be sent.
    public sealed class OfflineQueue
    {
        public sealed class Entry
        {
            public string Comment { get; set; } = "";
            public List<string> Files { get; set; } = new List<string>();
            public bool Keep { get; set; }
            public Dictionary<string, string> ExpectedLocks { get; set; }
            public List<string> PushOptions { get; set; } = new List<string>();
            public string Commit { get; set; } = "";
            public DateTimeOffset At { get; set; }
        }

        public List<Entry> Entries { get; set; } = new List<Entry>();

        public static string FileIn(string root) => Path.Combine(root, ".git", "pdm-queue.json");

        public static OfflineQueue Load(string root)
        {
            var f = FileIn(root);
            if (!File.Exists(f)) return new OfflineQueue();
            try { return JsonSerializer.Deserialize<OfflineQueue>(File.ReadAllText(f), PdmSettings.Json) ?? new OfflineQueue(); }
            catch (JsonException) { return new OfflineQueue(); }
        }

        public void Save(string root)
        {
            var f = FileIn(root);
            if (Entries.Count == 0) { if (File.Exists(f)) File.Delete(f); return; }
            var temporary = f + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, PdmSettings.Json));
            if (File.Exists(f)) File.Replace(temporary, f, null);
            else File.Move(temporary, f);
        }
    }

    // Previews wait here until the portal has indexed the check in, then go up. Kept on disk across restarts.
    public sealed class PreviewQueue
    {
        public sealed class Item
        {
            public string Oid { get; set; } = "";
            public string Png { get; set; }
            public string Glb { get; set; }
            public string Commit { get; set; }
            public DateTimeOffset RetryAfter { get; set; }
            public string Path { get; set; } = "";
            public DateTimeOffset Since { get; set; }
        }

        private readonly string _dir;
        private static readonly ConcurrentDictionary<string, object> Gates =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate;

        public PreviewQueue(string dataDir)
        {
            _dir = System.IO.Path.Combine(dataDir, "previews");
            _gate = Gates.GetOrAdd(_dir, _ => new object());
            Directory.CreateDirectory(_dir);
        }

        public string Folder => _dir;

        private string ListFile => System.IO.Path.Combine(_dir, "pending.json");

        public List<Item> Pending()
        {
            lock (_gate)
            {
                if (!File.Exists(ListFile)) return new List<Item>();
                try { return JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(ListFile), PdmSettings.Json) ?? new List<Item>(); }
                catch (JsonException) { return new List<Item>(); }
            }
        }

        private void SaveList(List<Item> items)
        {
            var temporary = ListFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(items, PdmSettings.Json));
            if (File.Exists(ListFile)) File.Replace(temporary, ListFile, null);
            else File.Move(temporary, ListFile);
        }

        public void Schedule(string oid, string path, string commit)
        {
            if (string.IsNullOrEmpty(commit)) return;
            lock (_gate)
            {
                var list = Pending();
                if (list.Any(x => x.Oid == oid)) return;
                list.Add(new Item { Oid = oid, Path = path, Commit = commit, Since = DateTimeOffset.UtcNow });
                SaveList(list);
            }
        }

        public void RetryLater(Item item)
        {
            lock (_gate)
            {
                var list = Pending();
                var existing = list.FirstOrDefault(x => x.Oid == item.Oid);
                if (existing == null) return;
                if (existing.Since <= DateTimeOffset.UtcNow.AddDays(-1)) list.Remove(existing);
                else existing.RetryAfter = DateTimeOffset.UtcNow.AddMinutes(5);
                SaveList(list);
            }
        }

        public void SkipGeneration(Item item)
        {
            lock (_gate)
            {
                var list = Pending();
                if (list.RemoveAll(x => x.Oid == item.Oid && x.Commit != null) > 0) SaveList(list);
            }
        }

        // Copies the files into the queue folder, named by oid.
        public void Add(string oid, string vaultPath, Previews p)
        {
            if (p == null || (p.Png == null && p.Glb == null)) return;
            lock (_gate)
            {
                var list = Pending();
                var existing = list.FirstOrDefault(x => x.Oid == oid);
                if (existing != null && existing.Commit == null) return;
                if (existing != null) list.Remove(existing);
                var item = new Item { Oid = oid, Path = vaultPath, Since = existing?.Since ?? DateTimeOffset.UtcNow };
                if (p.Png != null && File.Exists(p.Png)) { item.Png = System.IO.Path.Combine(_dir, oid + ".png"); File.Copy(p.Png, item.Png, true); }
                if (p.Glb != null && File.Exists(p.Glb)) { item.Glb = System.IO.Path.Combine(_dir, oid + ".glb"); File.Copy(p.Glb, item.Glb, true); }
                list.Add(item);
                SaveList(list);
            }
        }

        // Tries to upload everything waiting. Items older than a day are dropped.
        public async Task<int> FlushAsync(PortalClient portal, CancellationToken ct)
        {
            var sent = 0;
            foreach (var it in Pending().Where(x => x.Commit == null))
            {
                ct.ThrowIfCancellationRequested();
                var done = true;
                try
                {
                    if (it.Png != null && File.Exists(it.Png)) done &= await portal.UploadPreviewAsync(it.Oid, "preview.png", it.Png, ct).ConfigureAwait(false);
                    if (done && it.Glb != null && File.Exists(it.Glb)) done &= await portal.UploadPreviewAsync(it.Oid, "preview.glb", it.Glb, ct).ConfigureAwait(false);
                }
                catch (PdmException ex) { Log.Info("Preview upload later: " + ex.Message); done = false; }
                if (!done && it.Since > DateTimeOffset.UtcNow.AddDays(-1)) continue;
                lock (_gate)
                {
                    var list = Pending();
                    if (list.RemoveAll(x => x.Oid == it.Oid && x.Since == it.Since) == 0) continue;
                    SaveList(list);
                    TryDelete(it.Png);
                    TryDelete(it.Glb);
                }
                if (done)
                {
                    sent++;
                    Log.Info("Previews uploaded for " + it.Path);
                }
            }
            return sent;
        }

        private static void TryDelete(string f)
        {
            try { if (f != null && File.Exists(f)) File.Delete(f); } catch (IOException) { }
        }

        public static string LfsOid(string fullPath)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }
    }
}

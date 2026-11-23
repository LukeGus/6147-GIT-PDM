using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed class StatusInputs
    {
        public List<string> Tracked { get; set; } = new List<string>();
        public List<StatusEntry> Local { get; set; } = new List<StatusEntry>();
        public List<StatusEntry> Server { get; set; } = new List<StatusEntry>();
        public List<LockInfo> Locks { get; set; } = new List<LockInfo>();
        public string Me { get; set; } = "";
        public Dictionary<string, PortalFileState> Portal { get; set; } = new Dictionary<string, PortalFileState>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Queued { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Pointers { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> LockableExts { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    // One line of git status or git diff --name-status. Code is M, A, D, R, ? (untracked).
    public sealed class StatusEntry
    {
        public string Code { get; set; } = "";
        public string Path { get; set; } = "";
        public string OldPath { get; set; }
    }

    // Turns Git, lock and portal facts into one status per file. No I/O, so it is easy to test.
    public static class StatusMerge
    {
        public static Dictionary<string, FileStatus> Merge(StatusInputs i)
        {
            var map = new Dictionary<string, FileStatus>(StringComparer.OrdinalIgnoreCase);
            FileStatus Get(string p)
            {
                if (!map.TryGetValue(p, out var s))
                    map[p] = s = new FileStatus { Path = p, Lockable = VaultPaths.IsLockable(i.LockableExts, p) };
                return s;
            }

            foreach (var p in i.Tracked)
            {
                var s = Get(p);
                s.Tracked = true;
                s.Exists = true;
            }
            foreach (var e in i.Local)
            {
                var s = Get(e.Path);
                switch (e.Code)
                {
                    case "?": s.New = true; s.Exists = true; break;
                    case "A": s.New = true; s.Exists = true; break;
                    case "D": s.DeletedLocally = true; s.Exists = false; break;
                    case "R":
                        s.New = true; s.Exists = true;
                        if (e.OldPath != null) { var o = Get(e.OldPath); o.DeletedLocally = true; o.Exists = false; }
                        break;
                    default: s.Modified = true; break;
                }
            }
            foreach (var e in i.Server)
            {
                switch (e.Code)
                {
                    case "D": Get(e.Path).DeletedOnServer = true; break;
                    case "A":
                        var a = Get(e.Path);
                        if (a.Tracked) a.OutOfDate = true; else a.NewOnServer = true;
                        break;
                    case "R":
                        Get(e.Path).NewOnServer = true;
                        if (e.OldPath != null) Get(e.OldPath).DeletedOnServer = true;
                        break;
                    default: Get(e.Path).OutOfDate = true; break;
                }
            }
            foreach (var l in i.Locks)
            {
                var s = Get(l.Path);
                s.Lock = l;
                s.LockMine = string.Equals(l.Owner, i.Me, StringComparison.OrdinalIgnoreCase);
            }
            foreach (var q in i.Queued) Get(q).Queued = true;
            foreach (var p in i.Pointers) if (map.TryGetValue(p, out var s)) s.NotDownloaded = true;
            foreach (var kv in i.Portal)
            {
                if (!map.TryGetValue(kv.Key, out var s)) continue;
                s.PortalState = kv.Value.State;
                s.Revision = kv.Value.Revision;
                s.Number = kv.Value.Number;
                s.Description = kv.Value.Description;
                s.PortalId = kv.Value.Id;
            }
            foreach (var key in map.Keys.Where(VaultPaths.IsHidden).ToList()) map.Remove(key);
            return map;
        }

        // git status --porcelain=v2 -z --untracked-files=all
        public static List<StatusEntry> ParsePorcelainV2(string z)
        {
            var list = new List<StatusEntry>();
            var parts = (z ?? "").Split('\0');
            for (var k = 0; k < parts.Length; k++)
            {
                var rec = parts[k];
                if (rec.Length < 2) continue;
                switch (rec[0])
                {
                    case '?':
                        list.Add(new StatusEntry { Code = "?", Path = rec.Substring(2) });
                        break;
                    case '1':
                    {
                        // 1 XY sub mH mI mW hH hI path
                        var f = rec.Split(new[] { ' ' }, 9);
                        if (f.Length < 9) break;
                        list.Add(new StatusEntry { Code = CodeOf(f[1]), Path = f[8] });
                        break;
                    }
                    case '2':
                    {
                        // 2 XY sub mH mI mW hH hI Xscore path \0 origPath
                        var f = rec.Split(new[] { ' ' }, 10);
                        if (f.Length < 10) break;
                        var orig = k + 1 < parts.Length ? parts[++k] : null;
                        list.Add(new StatusEntry { Code = "R", Path = f[9], OldPath = orig });
                        break;
                    }
                    case 'u':
                    {
                        var f = rec.Split(new[] { ' ' }, 11);
                        if (f.Length >= 11) list.Add(new StatusEntry { Code = "M", Path = f[10] });
                        break;
                    }
                }
            }
            return list;
        }

        private static string CodeOf(string xy)
        {
            if (xy.Contains('A')) return "A";
            if (xy.Contains('D')) return "D";
            return "M";
        }

        // git diff --name-status -z
        public static List<StatusEntry> ParseNameStatus(string z)
        {
            var list = new List<StatusEntry>();
            var parts = (z ?? "").Split('\0');
            for (var k = 0; k < parts.Length; k++)
            {
                var code = parts[k];
                if (code.Length == 0) continue;
                var c = code.Substring(0, 1);
                if ((c == "R" || c == "C") && k + 2 < parts.Length)
                {
                    var old = parts[++k];
                    var now = parts[++k];
                    if (c == "C") list.Add(new StatusEntry { Code = "A", Path = now });
                    else list.Add(new StatusEntry { Code = "R", Path = now, OldPath = old });
                }
                else if (k + 1 < parts.Length)
                {
                    list.Add(new StatusEntry { Code = c == "T" ? "M" : c, Path = parts[++k] });
                }
            }
            return list;
        }

        // git lfs locks --json gives an array; --verify --json gives { ours: [...], theirs: [...] }.
        public static List<LockInfo> ParseLocks(string json)
        {
            var list = new List<LockInfo>();
            if (string.IsNullOrWhiteSpace(json)) return list;
            using (var doc = JsonDocument.Parse(json))
            {
                void Add(JsonElement arr)
                {
                    if (arr.ValueKind != JsonValueKind.Array) return;
                    foreach (var l in arr.EnumerateArray())
                    {
                        var li = new LockInfo
                        {
                            Id = l.TryGetProperty("id", out var id) ? id.GetString() : "",
                            Path = l.TryGetProperty("path", out var p) ? p.GetString() : "",
                            Owner = l.TryGetProperty("owner", out var o) && o.ValueKind == JsonValueKind.Object &&
                                    o.TryGetProperty("name", out var n) ? n.GetString() : "",
                        };
                        if (l.TryGetProperty("locked_at", out var at) && DateTimeOffset.TryParse(at.GetString(), out var when)) li.LockedAt = when;
                        list.Add(li);
                    }
                }
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array) Add(root);
                else
                {
                    if (root.TryGetProperty("ours", out var ours)) Add(ours);
                    if (root.TryGetProperty("theirs", out var theirs)) Add(theirs);
                }
            }
            return list;
        }
    }
}

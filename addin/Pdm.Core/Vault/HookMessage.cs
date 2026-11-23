using System;
using System.Collections.Generic;
using System.Linq;

namespace Frc6147.Pdm.Core.Vault
{
    // Pulls the server hook's plain message out of git push output ("remote: ..." lines).
    public static class HookMessage
    {
        public const string Start = "Your check-in was stopped.";

        // Null when the output has no hook message.
        public static string From(string pushErr)
        {
            if (string.IsNullOrEmpty(pushErr) || pushErr.IndexOf(Start, StringComparison.Ordinal) < 0) return null;
            var lines = new List<string>();
            var on = false;
            foreach (var raw in pushErr.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.StartsWith("remote:")) line = line.Substring(7);
                line = line.Trim();
                if (!on)
                {
                    if (line.StartsWith(Start, StringComparison.Ordinal)) on = true;
                    else continue;
                }
                if (line.StartsWith("To ", StringComparison.Ordinal) || line.StartsWith("! [remote rejected]") ||
                    line.StartsWith("error:", StringComparison.Ordinal)) break;
                if (line.Length > 0) lines.Add(line);
            }
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        // git-lfs checks locks itself before the push (locksverify): "* path - owner" lines.
        public static string FromLfs(string pushErr)
        {
            if (string.IsNullOrEmpty(pushErr)) return null;
            var listed = pushErr.IndexOf("Unable to push locked files", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!listed && pushErr.IndexOf("Cannot update locked files", StringComparison.OrdinalIgnoreCase) < 0) return null;
            var lines = new List<string> { Start, };
            foreach (var raw in pushErr.Split('\n'))
            {
                var l = raw.Trim();
                if (!l.StartsWith("* ")) continue;
                var dash = l.LastIndexOf(" - ", StringComparison.Ordinal);
                if (dash < 0) continue;
                var path = l.Substring(2, dash - 2);
                var owner = l.Substring(dash + 3).Trim();
                lines.Add(VaultPaths.FileName(path) + " is checked out by " + owner + ". Ask " + owner + " to check it in first.");
            }
            if (lines.Count == 1) lines.Add("Someone else has one of these files checked out. Get latest to see who.");
            return string.Join("\n", lines);
        }

        // Someone pushed first, so we need to get their change and try again.
        public static bool IsBehind(string pushErr) =>
            (pushErr ?? "").IndexOf("non-fast-forward", StringComparison.OrdinalIgnoreCase) >= 0 ||
            (pushErr ?? "").IndexOf("fetch first", StringComparison.OrdinalIgnoreCase) >= 0 ||
            (pushErr ?? "").IndexOf("[rejected]", StringComparison.OrdinalIgnoreCase) >= 0 && HookMessage.From(pushErr) == null;
    }
}

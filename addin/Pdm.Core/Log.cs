using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Frc6147.Pdm.Core
{
    // One log file per day. Every line goes through Scrub, so tokens never reach the disk.
    public static class Log
    {
        private static readonly object Gate = new object();
        private static string _dir;
        private static int _keepDays = 14;
        private static string _who = "pdm";

        public static event Action<string> Line;

        public static string Folder => _dir;

        public static void Init(string dir, int keepDays, string who)
        {
            _dir = PdmPaths.Expand(dir);
            _keepDays = keepDays;
            _who = who;
            try
            {
                Directory.CreateDirectory(_dir);
                foreach (var f in Directory.GetFiles(_dir, "*.log").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-keepDays)))
                    File.Delete(f);
            }
            catch { }
        }

        public static void Info(string text) => Write("INFO", text);
        public static void Warn(string text) => Write("WARN", text);
        public static void Error(string where, Exception ex) => Write("ERROR", where + ": " + ex);

        public static void Write(string level, string text)
        {
            var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " " + Scrub(text);
            Line?.Invoke(line);
            if (_dir == null) return;
            try
            {
                lock (Gate)
                    File.AppendAllText(Path.Combine(_dir, _who + "-" + DateTime.Now.ToString("yyyy-MM-dd") + ".log"), line + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        private static readonly Regex[] Secrets =
        {
            new Regex(@"(?i)(authorization:\s*(bearer|token|basic)\s+)\S+"),
            new Regex(@"(?i)((access_token|refresh_token|password|code_verifier|code|token)[""']?\s*[=:]\s*[""']?)[^\s&""',}]+"),
            new Regex(@"(?i)(https?://)[^/\s:@]+(:[^/\s@]*)?@"),
            new Regex(@"\beyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+"),
        };

        // Removes tokens, passwords and user info in URLs.
        public static string Scrub(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var s = Secrets[0].Replace(text, "$1***");
            s = Secrets[1].Replace(s, "$1***");
            s = Secrets[2].Replace(s, "$1***@");
            s = Secrets[3].Replace(s, "***");
            return s;
        }
    }
}

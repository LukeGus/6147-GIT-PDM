using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Frc6147.Pdm.Core.Auth
{
    // git credential helper protocol: key=value lines on stdin, answer on stdout.
    // Only answers for our Gitea server, with the signed in login and a fresh token.
    public static class CredentialHelper
    {
        public static Dictionary<string, string> Parse(TextReader input)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Length == 0) break;
                var eq = line.IndexOf('=');
                if (eq > 0) d[line.Substring(0, eq)] = line.Substring(eq + 1);
            }
            return d;
        }

        public static bool IsOurServer(Dictionary<string, string> req, PdmSettings s)
        {
            if (!req.TryGetValue("host", out var host)) return false;
            var u = new Uri(s.GiteaUrl);
            req.TryGetValue("protocol", out var proto);
            return string.Equals(host, u.Authority, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(proto ?? u.Scheme, u.Scheme, StringComparison.OrdinalIgnoreCase);
        }

        // Returns what to print, or "" to let git go on without us.
        public static string Answer(string op, Dictionary<string, string> req, PdmSettings s, AuthService auth)
        {
            if (op != "get" || !IsOurServer(req, s)) return "";
            try
            {
                var t = auth.GetValidAsync(CancellationToken.None).GetAwaiter().GetResult();
                var sb = new StringBuilder();
                sb.Append("protocol=").Append(req.TryGetValue("protocol", out var p) ? p : new Uri(s.GiteaUrl).Scheme).Append('\n');
                sb.Append("host=").Append(req["host"]).Append('\n');
                sb.Append("username=").Append(t.Login).Append('\n');
                sb.Append("password=").Append(t.AccessToken).Append('\n');
                return sb.ToString();
            }
            catch (PdmException ex)
            {
                Log.Warn("Credential helper: " + ex.Message);
                return "";
            }
        }
    }
}

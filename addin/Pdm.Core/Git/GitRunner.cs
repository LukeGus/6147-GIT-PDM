using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Frc6147.Pdm.Core.Git
{
    public sealed class GitResult
    {
        public int ExitCode { get; set; }
        public string Out { get; set; } = "";
        public string Err { get; set; } = "";
        public bool Ok => ExitCode == 0;
    }

    public sealed class GitOptions
    {
        public Dictionary<string, string> Env { get; } = new Dictionary<string, string>();
        public string StdIn { get; set; }
        public Action<string> OnErrLine { get; set; }
        public bool Quiet { get; set; }
    }

    // Runs the bundled git.exe only. Never a system Git, never the user's global config or hooks.
    public sealed class GitRunner
    {
        private readonly string _gitExe;
        private readonly string _lfsDir;
        private readonly string _globalConfig;

        public GitRunner(string dataDir) : this(PdmPaths.GitExe, PdmPaths.GitLfsDir, dataDir) { }

        public GitRunner(string gitExe, string lfsDir, string dataDir)
        {
            _gitExe = gitExe;
            _lfsDir = lfsDir;
            _globalConfig = Path.Combine(dataDir, "gitconfig");
            if (!File.Exists(_gitExe)) throw new PdmException("The add-in's Git is missing (" + _gitExe + "). Reinstall the add-in.");
            WriteGlobalConfig();
        }

        public string GlobalConfigPath => _globalConfig;

        // Our own "global" config. It stands in for ~/.gitconfig, which may hold hooks or helpers we must not run.
        private void WriteGlobalConfig()
        {
            const string text =
                "# Written by the 6147 PDM add-in. Changes here are replaced.\n" +
                "[filter \"lfs\"]\n\tclean = git-lfs clean -- %f\n\tsmudge = git-lfs smudge -- %f\n\tprocess = git-lfs filter-process\n\trequired = true\n" +
                "[core]\n\tautocrlf = false\n\tlongpaths = true\n\tquotepath = false\n" +
                "[init]\n\tdefaultBranch = main\n" +
                "[advice]\n\tdetachedHead = false\n";
            try
            {
                if (!File.Exists(_globalConfig) || File.ReadAllText(_globalConfig) != text)
                    File.WriteAllText(_globalConfig, text, new UTF8Encoding(false));
            }
            catch (IOException) { }
        }

        public Task<GitResult> RunAsync(string cwd, IEnumerable<string> args, CancellationToken ct = default, GitOptions opt = null) =>
            Task.Run(() => Run(cwd, args.ToList(), opt ?? new GitOptions(), ct), ct);

        public Task<GitResult> RunAsync(string cwd, params string[] args) => RunAsync(cwd, args, default, null);

        // Like RunAsync, but throws a PdmException with git's message when it fails.
        public async Task<GitResult> CheckAsync(string cwd, IEnumerable<string> args, CancellationToken ct = default, GitOptions opt = null)
        {
            var list = args.ToList();
            var r = await RunAsync(cwd, list, ct, opt).ConfigureAwait(false);
            if (!r.Ok) throw new GitException(list, r);
            return r;
        }

        private GitResult Run(string cwd, List<string> args, GitOptions opt, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(_gitExe, string.Join(" ", args.Select(Quote)))
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var k in psi.EnvironmentVariables.Keys.Cast<string>().ToList())
                if (k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) && !k.Equals("GIT_TRACE", StringComparison.OrdinalIgnoreCase))
                    psi.EnvironmentVariables.Remove(k);
            psi.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"] = "1";
            psi.EnvironmentVariables["GIT_CONFIG_GLOBAL"] = _globalConfig;
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
            psi.EnvironmentVariables["GIT_ASKPASS"] = "";
            psi.EnvironmentVariables["SSH_ASKPASS"] = "";
            psi.EnvironmentVariables["LC_ALL"] = "C";
            psi.EnvironmentVariables["LANG"] = "C";
            var path = psi.EnvironmentVariables["PATH"] ?? "";
            psi.EnvironmentVariables["PATH"] = _lfsDir + ";" + Path.GetDirectoryName(_gitExe) + ";" + path;
            foreach (var kv in opt.Env) psi.EnvironmentVariables[kv.Key] = kv.Value;

            if (!opt.Quiet) Log.Info("git " + string.Join(" ", args) + "  (in " + cwd + ")");
            var started = DateTime.UtcNow;
            using (var p = new Process { StartInfo = psi })
            {
                var outText = new StringBuilder();
                var errText = new StringBuilder();
                p.Start();
                var errTask = Task.Run(() => ReadErr(p.StandardError, errText, opt.OnErrLine));
                var outTask = p.StandardOutput.ReadToEndAsync();
                try
                {
                    if (opt.StdIn != null) p.StandardInput.Write(opt.StdIn);
                    p.StandardInput.Close();
                }
                catch (IOException) { }
                using (ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } }))
                {
                    p.WaitForExit();
                    outText.Append(outTask.Result);
                    errTask.Wait();
                }
                ct.ThrowIfCancellationRequested();
                var r = new GitResult { ExitCode = p.ExitCode, Out = outText.ToString(), Err = errText.ToString() };
                if (!opt.Quiet)
                {
                    var secs = (DateTime.UtcNow - started).TotalSeconds.ToString("0.0");
                    Log.Info("  exit " + r.ExitCode + " in " + secs + " s" + (r.Ok || r.Err.Length == 0 ? "" : ": " + Trim(r.Err)));
                }
                return r;
            }
        }

        // Git progress uses \r to redraw a line, so split on both \r and \n.
        private static void ReadErr(StreamReader reader, StringBuilder all, Action<string> onLine)
        {
            var line = new StringBuilder();
            var buf = new char[1024];
            int n;
            while ((n = reader.Read(buf, 0, buf.Length)) > 0)
            {
                for (var i = 0; i < n; i++)
                {
                    var c = buf[i];
                    all.Append(c);
                    if (c == '\r' || c == '\n')
                    {
                        if (line.Length > 0) { Notify(onLine, line.ToString()); line.Clear(); }
                    }
                    else line.Append(c);
                }
            }
            if (line.Length > 0) Notify(onLine, line.ToString());
        }

        private static void Notify(Action<string> onLine, string s)
        {
            try { onLine?.Invoke(s); } catch { }
        }

        private static string Trim(string s)
        {
            s = s.Trim();
            return s.Length > 600 ? s.Substring(0, 600) + "..." : s;
        }

        // Windows command line quoting, the rules CommandLineToArgvW uses.
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\n', '\v' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            var slashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', slashes); sb.Append(c); }
                slashes = 0;
            }
            sb.Append('\\', slashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }

    public sealed class GitException : PdmException
    {
        public GitResult Result { get; }

        public GitException(IList<string> args, GitResult r)
            : base(Friendly(r) ?? ("Git stopped with an error (" + (args.Count > 0 ? args[0] : "") + "). See the log for details."))
        {
            Result = r;
        }

        public bool Offline => Friendly(Result) == CouldNotReach;

        public const string CouldNotReach = "Could not reach the server. Check your internet connection, then try again.";

        private static string Friendly(GitResult r)
        {
            var e = r.Err ?? "";
            if (e.IndexOf("Could not resolve host", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("Failed to connect", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("Connection timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("Connection refused", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("connectex", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("dial tcp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("No connection could be made", StringComparison.OrdinalIgnoreCase) >= 0)
                return CouldNotReach;
            if (e.IndexOf("Authentication failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("terminal prompts disabled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.IndexOf("401", StringComparison.Ordinal) >= 0 && e.IndexOf("Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0)
                return "The server did not accept your sign in. Sign in again from the 6147 tab.";
            return null;
        }
    }
}

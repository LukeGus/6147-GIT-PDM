using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.Cli
{
    // pdm.exe [--profile name] [--vault path] <command> ...
    internal static class Program
    {
        private const string Usage = @"6147 PDM from a terminal.

pdm [--profile NAME] [--vault PATH] COMMAND

  login                 sign in with the browser
  login --token-stdin   sign in with a Gitea token read from stdin (tests)
  logout                forget the sign in
  whoami                who is signed in
  setup [--folders A,B] set up the vault (clone, settings, downloads)
  folders [A,B | --all] show or change which folders download
  status [--all|--json] files that are not up to date
  get                   Get latest
  checkout FILE...      check out files (vault paths)
  checkin -m TEXT [--keep] FILE...   check in files
  delete -m TEXT FILE   delete a checked out file
  undo FILE...          undo check out
  send                  send check ins that waited while offline
  number SUB part|assembly [DESC]   get the next part number
  locks                 who has what checked out
  tools                 apply or reset SOLIDWORKS settings
  prune                 free disk space from old versions
  credential get        git credential helper (git calls this)

Exit codes: 0 done, 1 something was refused, 2 bad command, 3 sign in needed, 4 server not reachable.";

        [STAThread]
        private static int Main(string[] argv)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var args = argv.ToList();
            var profile = Take(args, "--profile") ?? "default";
            var vaultPath = Take(args, "--vault");
            if (args.Count == 0 || args[0] == "help" || args[0] == "--help" || args[0] == "-h") { Console.WriteLine(Usage); return args.Count == 0 ? 2 : 0; }
            var cmd = args[0];
            args.RemoveAt(0);

            PdmSettings settings;
            try { settings = PdmSettings.LoadDefault(); }
            catch (PdmException ex) { Console.Error.WriteLine(ex.Message); return 2; }
            Log.Init(settings.LogDir, settings.LogKeepDays, cmd == "credential" ? "pdm-credential" : "pdm-cli");

            try
            {
                if (cmd == "update-worker" && args.Count == 2 && int.TryParse(args[0], out int pid) &&
                    long.TryParse(args[1], out long started))
                {
                    Update.CheckAsync(settings, pid, started).GetAwaiter().GetResult();
                    return 0;
                }
                if (cmd == "cleanup-uninstall") return InstallTools.CleanupUninstall(settings);
                using (var session = new PdmSession(settings, profile, "pdm-cli"))
                {
                    if (cmd == "tools") return InstallTools.Show(session);
                    if (cmd == "check-uninstall") return InstallTools.CheckUninstallAsync(session, args.Contains("--silent")).GetAwaiter().GetResult();
                    return Run(session, cmd, args, vaultPath).GetAwaiter().GetResult();
                }
            }
            catch (SignInNeededException ex) { Console.Error.WriteLine(ex.Message + " Run: pdm login"); return 3; }
            catch (OfflineException ex) { Console.Error.WriteLine(ex.Message); return 4; }
            catch (Core.Git.GitException ex) when (ex.Offline) { Console.Error.WriteLine(ex.Message); return 4; }
            catch (PdmException ex) { Console.Error.WriteLine(ex.Message); return 1; }
            catch (Exception ex)
            {
                Log.Error(cmd, ex);
                Console.Error.WriteLine("Something went wrong: " + ex.Message + " (details in the log, " + Log.Folder + ")");
                return 1;
            }
        }

        private static async Task<int> Run(PdmSession s, string cmd, List<string> args, string vaultPath)
        {
            var ct = CancellationToken.None;
            // One line per step, not one per percent.
            string lastStep = null;
            var progress = new Progress<OpProgress>(p =>
            {
                var step = p.Total > 0 ? p.Text.Split(' ')[0] : p.Text.Split(',')[0];
                if (step == lastStep && !(p.Total > 0 && p.Done == p.Total)) return;
                lastStep = step;
                Console.Error.WriteLine("  " + p.Text);
            });
            switch (cmd)
            {
                case "credential":
                {
                    var op = args.FirstOrDefault() ?? "";
                    var req = CredentialHelper.Parse(Console.In);
                    var answer = CredentialHelper.Answer(op, req, s.Settings, s.Auth);
                    Console.Out.Write(answer);
                    return 0;
                }
                case "login":
                {
                    TokenSet t;
                    if (args.Contains("--token-stdin")) t = await s.Auth.SignInWithTokenAsync(Console.In.ReadToEnd(), ct);
                    else
                    {
                        Console.WriteLine("Opening your browser to sign in...");
                        t = await s.Auth.SignInAsync(url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }), ct);
                    }
                    Console.WriteLine("Signed in as " + t.Login + ".");
                    return 0;
                }
                case "logout":
                    s.Auth.SignOut();
                    Console.WriteLine("Signed out.");
                    return 0;
                case "whoami":
                {
                    var t = s.Auth.Current;
                    Console.WriteLine(t == null ? "Not signed in." : t.Login + " (" + t.DisplayName + ")");
                    return t == null ? 3 : 0;
                }
            }

            await s.Auth.GetValidAsync(ct);
            var vault = s.OpenVault(new NoCadHost(), vaultPath);
            if (cmd == "setup")
            {
                var folders = Split(Take(args, "--folders"));
                await VaultSetup.CloneAsync(vault, folders, progress, ct);
                Console.WriteLine("Vault ready at " + vault.Root + ".");
                return 0;
            }
            if (!Vault.IsClone(vault.Root)) { Console.Error.WriteLine("No vault at " + vault.Root + ". Run: pdm setup"); return 1; }

            switch (cmd)
            {
                case "folders":
                {
                    if (args.Count == 0)
                    {
                        var picked = await VaultSetup.PickedFoldersAsync(vault, ct);
                        Console.WriteLine(picked.Count == 0 ? "All folders download." : "Downloading: " + string.Join(", ", picked));
                        foreach (var f in await VaultSetup.FolderChoicesAsync(vault, ct)) Console.WriteLine("  " + f);
                        return 0;
                    }
                    var list = args[0] == "--all" ? new List<string>() : Split(args[0]);
                    await VaultSetup.SetFoldersAsync(vault, list, progress, ct);
                    Console.WriteLine("Done.");
                    return 0;
                }
                case "status":
                {
                    var st = await vault.StatusAsync(true, ct);
                    var all = args.Contains("--all");
                    var rows = st.Files.Values.Where(f => all || f.Kind != StatusKind.UpToDate).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
                    if (args.Contains("--json"))
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            online = st.Online, queued = st.QueuedCheckIns,
                            files = rows.Select(f => new { path = f.Path, status = f.Kind.ToString(), words = f.Words, lockOwner = f.Lock?.Owner }),
                        }, PdmSettings.Json));
                        return 0;
                    }
                    Console.WriteLine((st.Online ? "Online" : "Offline") + ", " + s.Settings.GiteaHost + ", " + vault.Me + (st.QueuedCheckIns > 0 ? ", " + Vault.Plural(st.QueuedCheckIns, "check in") + " waiting" : ""));
                    foreach (var f in rows) Console.WriteLine("  " + f.Words.PadRight(32) + f.Path);
                    if (rows.Count == 0) Console.WriteLine("  Everything is up to date.");
                    return 0;
                }
                case "get": return Report(await vault.GetLatestAsync(progress, ct));
                case "checkout": return Report(await vault.CheckOutAsync(Paths(vault, args), progress, ct));
                case "undo": return Report(await vault.UndoCheckOutAsync(Paths(vault, args), progress, ct));
                case "send": return Report(await vault.SendQueuedAsync(progress, ct));
                case "checkin":
                {
                    var comment = Take(args, "-m") ?? Take(args, "--comment");
                    var keep = args.Remove("--keep");
                    return Report(await vault.CheckInAsync(new CheckInRequest { Comment = comment, KeepCheckedOut = keep, Files = Paths(vault, args) }, progress, ct));
                }
                case "delete":
                {
                    var comment = Take(args, "-m");
                    var paths = Paths(vault, args);
                    if (paths.Count != 1) { Console.Error.WriteLine("Usage: pdm delete -m REASON FILE"); return 2; }
                    return Report(await vault.DeleteAsync(paths[0], comment, ct));
                }
                case "number":
                {
                    // pdm number DT part "Bracket"
                    if (args.Count < 2) { Console.Error.WriteLine("Usage: pdm number SUBSYSTEM part|assembly [DESCRIPTION]"); return 2; }
                    var n = await s.Portal.ReserveNumberAsync(args[0].ToUpperInvariant(), args[1].ToLowerInvariant(), args.Count > 2 ? args[2] : null, ct);
                    Console.WriteLine(n);
                    return 0;
                }
                case "locks":
                {
                    await vault.FetchAsync(ct);
                    var locks = await vault.LocksAsync(ct);
                    foreach (var l in locks.OrderBy(l => l.Path)) Console.WriteLine("  " + l.Owner.PadRight(16) + " " + TimeWords.Since(l.LockedAt).PadRight(18) + " " + l.Path);
                    if (locks.Count == 0) Console.WriteLine("  Nothing is checked out.");
                    return 0;
                }
                case "prune":
                {
                    var st = s.State;
                    st.LastPrune = null;
                    st.Save(s.DataDir);
                    Console.WriteLine(await VaultSetup.MaybePruneAsync(vault, ct) ? "Done." : "Prune did not run, see the log.");
                    return 0;
                }
                default:
                    Console.Error.WriteLine("Unknown command " + cmd + ". Run: pdm help");
                    return 2;
            }
        }

        private static int Report(ActionResult r)
        {
            foreach (var n in r.Notes) Console.WriteLine(n);
            if (r.OutOfDate.Count > 0) Console.Error.WriteLine("Newer version on the server: " + string.Join(", ", r.OutOfDate) + ". Run: pdm get");
            foreach (var p in r.Problems) Console.Error.WriteLine(p);
            if (!string.IsNullOrEmpty(r.Message) && !r.Problems.Contains(r.Message)) Console.WriteLine(r.Message);
            if (r.Queued) return 4;
            return r.Ok ? 0 : 1;
        }

        // Accepts vault paths or full paths.
        private static List<string> Paths(Vault v, List<string> args) =>
            args.Where(a => !a.StartsWith("--")).Select(a => Path.IsPathRooted(a) ? v.ToVault(a) ?? a : a.Replace('\\', '/')).ToList();

        private static List<string> Split(string s) =>
            (s ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

        private static string Take(List<string> args, string name)
        {
            var i = args.IndexOf(name);
            if (i < 0 || i + 1 >= args.Count) return null;
            var v = args[i + 1];
            args.RemoveRange(i, 2);
            return v;
        }
    }
}

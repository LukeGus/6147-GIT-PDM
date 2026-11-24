using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Vault;
using Frc6147.Pdm.Windows;
using Microsoft.Win32;

namespace Frc6147.Pdm.Cli
{
    internal static class InstallTools
    {
        private const string InstallerState = @"Software\FRC 6147\PDM\Installer";

        public static int Show(PdmSession session)
        {
            using (var window = new Form
            {
                Text = "6147 PDM Tools", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false, MinimizeBox = false
            })
            using (var buttons = new FlowLayoutPanel
            {
                AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(16)
            })
            {
                window.Controls.Add(buttons);
                Add("Apply SOLIDWORKS settings", () =>
                {
                    RequireClosed();
                    var vault = session.State.VaultPath ?? VaultSetup.ChoosePath(session.Settings).Path;
                    if (!Vault.IsClone(vault)) throw new PdmException("Set up your vault in the 6147 PDM tab first.");
                    SolidWorksSettings.Apply(session.Settings, vault, force: true);
                    using (var key = Registry.CurrentUser.CreateSubKey(StartupKey())) key.SetValue("", 1, RegistryValueKind.DWord);
                    return "SOLIDWORKS settings applied.";
                });
                Add("Reset SOLIDWORKS settings", () =>
                {
                    RequireClosed();
                    SolidWorksSettings.Reset(session.Settings);
                    RestoreStartup();
                    return "SOLIDWORKS settings restored. Use Apply to turn team settings back on.";
                });
                window.ShowDialog();
                return 0;

                void Add(string label, Func<string> action)
                {
                    var button = new Button { Text = label, Width = 240, Height = 36 };
                    button.Click += (sender, args) =>
                    {
                        try { MessageBox.Show(window, action(), window.Text); }
                        catch (Exception ex) { Log.Error(label, ex); MessageBox.Show(window, ex is PdmException ? ex.Message : "The settings could not be changed. Tell an admin.", window.Text); }
                    };
                    buttons.Controls.Add(button);
                }
            }
        }

        public static async Task<int> CheckUninstallAsync(PdmSession session, bool silent)
        {
            RequireClosed();
            var settings = session.Settings;
            var warnings = new HashSet<string>();
            foreach (var name in Profiles(settings))
            {
                using (var profile = new PdmSession(settings, name, "pdm-cli"))
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                {
                    var roots = new[] { profile.State.VaultPath, PdmPaths.Expand(settings.VaultPath), PdmPaths.Expand(settings.VaultFallback) };
                    foreach (var root in roots.Where(root => !string.IsNullOrEmpty(root) && Vault.IsClone(root)).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (File.Exists(OfflineQueue.FileIn(root))) warnings.Add("A vault has check-ins waiting to be sent.");
                            var local = await profile.Git.RunAsync(root, new[] { "--no-optional-locks", "status", "--porcelain" }, timeout.Token);
                            if (!local.Ok) warnings.Add("Could not check for files changed on this PC.");
                            else if (!string.IsNullOrWhiteSpace(local.Out)) warnings.Add("A vault has changes on this PC.");
                            var ahead = await profile.Git.RunAsync(root, new[] { "rev-list", "--count", "refs/remotes/origin/" + settings.Branch + "..HEAD" }, timeout.Token);
                            if (!ahead.Ok) warnings.Add("Could not check for local check-ins.");
                            else if (int.TryParse(ahead.Out.Trim(), out int count) && count > 0) warnings.Add("A vault has check-ins stored only on this PC.");
                            var locks = await profile.Git.RunAsync(root, new[] { "lfs", "locks", "--json" }, timeout.Token);
                            var login = profile.Auth.Current?.Login;
                            if (!locks.Ok || login == null) warnings.Add("Could not check who has files checked out.");
                            else if (StatusMerge.ParseLocks(locks.Out).Any(l => l.Owner.Equals(login, StringComparison.OrdinalIgnoreCase)))
                                warnings.Add("You still have files checked out.");
                        }
                        catch (Exception ex) when (ex is PdmException || ex is OperationCanceledException || ex is IOException)
                        { warnings.Add("Could not check all vault work."); }
                    }
                }
            }

            if (warnings.Count > 0 && (silent || MessageBox.Show(
                string.Join(Environment.NewLine, warnings) + Environment.NewLine + Environment.NewLine +
                "Your vault files and checkouts will stay. Continue uninstalling?",
                "Remove 6147 PDM", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK))
                return 2;

            return 0;
        }

        public static int CleanupUninstall(PdmSettings settings)
        {
            RequireClosed();
            SolidWorksSettings.Reset(settings);
            foreach (var name in Profiles(settings)) new WindowsTokenStore(name, settings.GiteaHost).Delete();
            return 0;
        }

        private static List<string> Profiles(PdmSettings settings)
        {
            var profiles = Path.Combine(settings.InstallPath, "data");
            var names = Directory.Exists(profiles) ? Directory.GetDirectories(profiles).Select(Path.GetFileName).ToList() : new List<string>();
            if (!names.Contains("default", StringComparer.OrdinalIgnoreCase)) names.Add("default");
            return names;
        }

        private static void RequireClosed()
        {
            var processes = Process.GetProcessesByName("SLDWORKS");
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0) throw new PdmException("Save your work and close SOLIDWORKS, then try again.");
        }

        private static string StartupKey()
        {
            using (var installer = Registry.CurrentUser.OpenSubKey(InstallerState))
                return (string)installer?.GetValue("StartupKey") ??
                    throw new PdmException("Install 6147 PDM from the portal first.");
        }

        private static void RestoreStartup()
        {
            using (var installer = Registry.CurrentUser.OpenSubKey(InstallerState))
            {
                var path = StartupKey();
                if (installer.GetValue("StartupBefore") is int previous)
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(path)) key.SetValue("", previous, RegistryValueKind.DWord);
                }
                else Registry.CurrentUser.DeleteSubKey(path, false);
            }
        }
    }
}

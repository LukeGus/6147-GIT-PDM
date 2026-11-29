using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Cli
{
    internal static class Update
    {
        internal const string CaFileName = "pdm-update-ca.cer";

        private sealed class Release
        {
            public string Version { get; set; }
            public string Msi { get; set; }
            public string MsiSha256 { get; set; }
        }

        public static async Task CheckAsync(PdmSettings settings, int solidWorksPid, long started)
        {
            if (!string.Equals(PdmPaths.AddinDir, Path.Combine(settings.InstallPath, "app"), StringComparison.OrdinalIgnoreCase) ||
                !Uri.TryCreate(settings.UpdateUrl, UriKind.Absolute, out var feed) ||
                feed.Scheme != Uri.UriSchemeHttps)
                return;

            var cache = Path.Combine(settings.InstallPath, "updates");
            Directory.CreateDirectory(cache);
            FileStream checkLock;
            try { checkLock = new FileStream(Path.Combine(cache, "check.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return; }

            using (checkLock)
            using (var ca = LoadCa(settings.UpdateCaSha256))
            using (var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
                    TrustsFeed(certificate, chain, errors, ca, settings.UpdateCaSha256)
            })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) })
            {
                var json = await client.GetStringAsync(new Uri(feed, "latest.json")).ConfigureAwait(false);
                var release = JsonSerializer.Deserialize<Release>(json, PdmSettings.Json);
                if (!Version.TryParse(release?.Version, out var version) || version.Build < 0 || version.Revision >= 0 ||
                    version.ToString(3) != release.Version || version <= Version.Parse(PortalClient.BuildVersion)) return;
                var expectedName = "6147-PDM-" + release.Version + ".msi";
                if (release.Msi != expectedName || !IsDigest(release.MsiSha256))
                    throw new PdmException("The update information is incomplete.");
                var installer = Path.Combine(cache, expectedName);
                if (!File.Exists(installer) || !HashFile(installer).Equals(release.MsiSha256, StringComparison.OrdinalIgnoreCase))
                {
                    var temporary = installer + ".download";
                    try
                    {
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                        using (var response = await client.GetAsync(new Uri(feed, expectedName), HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var output = File.Create(temporary))
                                await input.CopyToAsync(output, 81920, timeout.Token).ConfigureAwait(false);
                        }
                        if (!HashFile(temporary).Equals(release.MsiSha256, StringComparison.OrdinalIgnoreCase))
                            throw new PdmException("The update download did not match its checksum.");
                        if (File.Exists(installer)) File.Delete(installer);
                        File.Move(temporary, installer);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }

                try
                {
                    using (var host = Process.GetProcessById(solidWorksPid))
                        if (host.ProcessName.Equals("SLDWORKS", StringComparison.OrdinalIgnoreCase) && host.StartTime.ToUniversalTime().Ticks == started)
                            host.WaitForExit();
                }
                catch (ArgumentException) { }

                if (!HashFile(installer).Equals(release.MsiSha256, StringComparison.OrdinalIgnoreCase))
                    throw new PdmException("The update download changed before setup.");
                StartInstall(installer, release.MsiSha256, cache);
            }
        }

        private static void StartInstall(string installer, string sha256, string cache)
        {
            // Wait for this worker to release the installed binaries before Windows Installer replaces them.
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var shell = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
            string Quote(string value) => "'" + value.Replace("'", "''") + "'";
            var log = Path.Combine(cache, "install.log");
            var args = "/i \"" + installer + "\" /quiet /norestart /l*v \"" + log + "\"";
            var command = "$worker = Get-Process -Id " + Process.GetCurrentProcess().Id + " -ErrorAction SilentlyContinue; " +
                "if ($worker) { $worker.WaitForExit() }; " +
                "while ($cad = Get-Process SLDWORKS -ErrorAction SilentlyContinue | Where-Object SessionId -eq " +
                Process.GetCurrentProcess().SessionId + ") { $cad | Wait-Process }; " +
                "if ((Get-FileHash -Algorithm SHA256 -LiteralPath " + Quote(installer) + ").Hash -ne " + Quote(sha256) + ") { exit 1 }; " +
                "Start-Process -Wait -WindowStyle Hidden -FilePath " + Quote(Path.Combine(system, "msiexec.exe")) +
                " -ArgumentList " + Quote(args);
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
            using (Process.Start(new ProcessStartInfo(shell, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cache })) { }
            Log.Info("Scheduled add-in installation. Windows Installer log: " + log);
        }

        private static X509Certificate2 LoadCa(string pin)
        {
            if (string.IsNullOrEmpty(pin)) return null;
            var file = Path.Combine(PdmPaths.AddinDir, CaFileName);
            if (!File.Exists(file)) return null;
            var ca = new X509Certificate2(file);
            if (Hash(ca.RawData).Equals(pin, StringComparison.OrdinalIgnoreCase)) return ca;
            ca.Dispose();
            throw new PdmException("The bundled update certificate does not match this installation.");
        }

        private static bool TrustsFeed(X509Certificate2 certificate, X509Chain peerChain, SslPolicyErrors errors,
            X509Certificate2 ca, string pin)
        {
            // Keep the HTTPS hostname and certificate checks from the transport.
            if (certificate == null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
                return false;
            // No pin: the feed has a public certificate, so normal Windows trust decides.
            if (string.IsNullOrEmpty(pin)) return errors == SslPolicyErrors.None;
            if (ca == null)
                return errors == SslPolicyErrors.None && peerChain != null && HasPinnedRoot(peerChain, pin);

            using (var chain = new X509Chain())
            {
                chain.ChainPolicy.ExtraStore.Add(ca);
                if (peerChain != null)
                    foreach (var element in peerChain.ChainElements)
                        chain.ChainPolicy.ExtraStore.Add(element.Certificate);
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // TLS server authentication
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                // Only the exact bundled root can substitute for Windows trust.
                return chain.Build(certificate) && chain.ChainElements.Count > 1 && HasPinnedRoot(chain, pin) &&
                    chain.ChainStatus.All(status => (status.Status & ~X509ChainStatusFlags.UntrustedRoot) == X509ChainStatusFlags.NoError);
            }
        }

        private static bool HasPinnedRoot(X509Chain chain, string pin) =>
            chain.ChainElements.Count > 0 && Hash(chain.ChainElements[chain.ChainElements.Count - 1].Certificate.RawData)
                .Equals(pin, StringComparison.OrdinalIgnoreCase);

        private static bool IsDigest(string value) =>
            value != null && value.Length == 64 && System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9a-fA-F]{64}\z");

        private static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return ToHex(sha.ComputeHash(data));
        }

        private static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path)) return ToHex(sha.ComputeHash(stream));
        }

        private static string ToHex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
    }
}

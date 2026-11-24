using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Cli
{
    internal static class Update
    {
        private sealed class Release
        {
            public string Version { get; set; }
            public string Installer { get; set; }
            public string Sha256 { get; set; }
        }

        public static async Task CheckAsync(PdmSettings settings, int solidWorksPid, long started)
        {
            if (!File.Exists(Path.Combine(settings.InstallPath, "unins000.exe")) ||
                !Uri.TryCreate(settings.UpdateUrl, UriKind.Absolute, out var feed) ||
                feed.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(settings.UpdateCaSha256))
                return;

            var cache = Path.Combine(settings.InstallPath, "updates");
            Directory.CreateDirectory(cache);
            FileStream checkLock;
            try { checkLock = new FileStream(Path.Combine(cache, "check.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return; }

            using (checkLock)
            using (var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
                    errors == SslPolicyErrors.None && chain != null && chain.ChainElements.Count > 0 &&
                    Hash(chain.ChainElements[chain.ChainElements.Count - 1].Certificate.RawData)
                        .Equals(settings.UpdateCaSha256, StringComparison.OrdinalIgnoreCase)
            })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) })
            {
                var json = await client.GetStringAsync(new Uri(feed, "latest.json")).ConfigureAwait(false);
                var release = JsonSerializer.Deserialize<Release>(json, PdmSettings.Json);
                if (!Version.TryParse(release?.Version, out var version) || version.Build < 0 || version.Revision >= 0 ||
                    version.ToString(3) != release.Version || version <= Version.Parse(PortalClient.BuildVersion)) return;
                var expectedName = "6147-PDM-" + release.Version + "-Setup.exe";
                if (release.Installer != expectedName || !IsDigest(release.Sha256))
                    throw new PdmException("The update information is incomplete.");
                var installer = Path.Combine(cache, expectedName);
                if (!File.Exists(installer) || !HashFile(installer).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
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
                        if (!HashFile(temporary).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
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

                if (!HashFile(installer).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new PdmException("The update download changed before setup.");
                using (var process = Process.Start(new ProcessStartInfo(installer,
                    "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /PDMWORKER=" + Process.GetCurrentProcess().Id)
                { UseShellExecute = false })) { }
            }
        }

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

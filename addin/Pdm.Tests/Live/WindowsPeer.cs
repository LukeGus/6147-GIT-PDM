using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.AddIn;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;
using Environment = System.Environment;

namespace Frc6147.Pdm.CadTests
{
    internal static partial class Program
    {
        private sealed class WindowsPeer : IDisposable
        {
            private readonly NamedPipeServerStream _pipe;
            private readonly StreamReader _reader;
            private readonly StreamWriter _writer;
            private readonly Process _process;

            private WindowsPeer(NamedPipeServerStream pipe, Process process)
            {
                _pipe = pipe;
                _process = process;
                _reader = new StreamReader(pipe);
                _writer = new StreamWriter(pipe) { AutoFlush = true };
            }

            public static async Task<WindowsPeer> Start(string sw, string folder)
            {
                var name = Environment.GetEnvironmentVariable("PDM_G14_WINDOWS_USER");
                if (string.IsNullOrEmpty(name)) return null;
                var exe = Environment.GetEnvironmentVariable("PDM_G14_PEER_EXE");
                var settings = Environment.GetEnvironmentVariable("PDM_G14_PEER_SETTINGS");
                var account = new NTAccount(Environment.MachineName, name);
                var permissions = new PipeSecurity();
                using (var me = WindowsIdentity.GetCurrent())
                    permissions.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                permissions.AddAccessRule(new PipeAccessRule(account.Translate(typeof(SecurityIdentifier)),
                    PipeAccessRights.ReadWrite, AccessControlType.Allow));
                var pipeName = "6147-cad-" + Guid.NewGuid().ToString("N");
                var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 0, 0, permissions);
                WindowsPeer peer = null;
                Process process = null;
                try
                {
                    using (var password = new SecureString())
                    {
                        foreach (var c in Console.ReadLine() ?? "") password.AppendChar(c);
                        process = Process.Start(new ProcessStartInfo(exe, $"windows-peer {pipeName} \"{settings}\" \"{sw}\"")
                        {
                            UseShellExecute = false,
                            WorkingDirectory = Path.GetDirectoryName(exe),
                            UserName = name,
                            Domain = Environment.MachineName,
                            LoadUserProfile = true,
                            Password = password,
                            WindowStyle = ProcessWindowStyle.Hidden
                        });
                    }
                    using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                        await pipe.WaitForConnectionAsync(deadline.Token);
                    peer = new WindowsPeer(pipe, process);
                    var identity = await PeerLine(peer._reader);
                    Check(string.Equals(identity, account.Value, StringComparison.OrdinalIgnoreCase), "B signed in under Windows account " + identity);
                    var token = Console.ReadLine();
                    if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("Missing rehearsal sign-in token.");
                    await peer._writer.WriteLineAsync(token);
                    await peer._writer.WriteLineAsync(folder);
                    Check(await PeerLine(peer._reader) == "ready", "B cloned the rehearsal vault with a separate Windows profile");
                    return peer;
                }
                catch
                {
                    if (peer != null) peer.Dispose();
                    else
                    {
                        pipe.Dispose();
                        process?.Dispose();
                    }
                    throw;
                }
            }

            public async Task<string> Call(string command, string path)
            {
                await _writer.WriteLineAsync(command);
                await _writer.WriteLineAsync(path);
                return await PeerLine(_reader);
            }

            public void Dispose()
            {
                _pipe.Dispose();
                if (!_process.WaitForExit(90000))
                {
                    try { _process.Kill(); } catch (InvalidOperationException) { }
                    _process.WaitForExit(15000);
                }
                _process.Dispose();
            }
        }

        // ExitApp can return while SOLIDWORKS keeps running and holding the shared runtime folder.
        private static void CloseSolidWorks(SldWorks sw)
        {
            if (sw == null) return;
            using (var process = Process.GetProcessById(sw.GetProcessID()))
            {
                sw.ExitApp();
                if (process.WaitForExit(60000)) return;
                process.Kill();
                process.WaitForExit(15000);
            }
        }

        private static async Task<string> PeerLine(StreamReader reader)
        {
            var read = reader.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromMinutes(3))) != read)
                throw new TimeoutException("The second Windows account did not answer.");
            var line = await read;
            if (line == null) throw new IOException("The second Windows account ended the rehearsal.");
            if (line.StartsWith("error: ", StringComparison.Ordinal)) throw new InvalidOperationException(line.Substring(7));
            return line;
        }

        private static async Task RunWindowsPeer(string pipeName, string settingsPath, string exe)
        {
            using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await pipe.ConnectAsync(30000);
                var reader = new StreamReader(pipe);
                var writer = new StreamWriter(pipe) { AutoFlush = true };
                try
                {
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                            throw new InvalidOperationException("B must use a standard Windows account.");
                        await writer.WriteLineAsync(identity.Name);
                    }
                    var token = await PeerLine(reader);
                    var folder = await PeerLine(reader);
                    Environment.SetEnvironmentVariable("PDM_SETTINGS", settingsPath);
                    var settings = PdmSettings.LoadDefault();
                    var workspace = Path.Combine(Path.GetDirectoryName(PdmPaths.Expand(settings.VaultFallback)), pipeName);
                    var root = Path.Combine(workspace, "Vault");
                    Directory.CreateDirectory(workspace);
                    Environment.CurrentDirectory = workspace;
                    Environment.SetEnvironmentVariable("PDM_DATA_DIR", Path.Combine(workspace, "Data"));
                    var installed = Path.Combine(PdmPaths.Expand(settings.InstallDir), "app");
                    Environment.SetEnvironmentVariable("PDM_TOOLS_DIR", Path.Combine(installed, "tools"));
                    Environment.SetEnvironmentVariable("PDM_EXE", Path.Combine(installed, "pdm.exe"));
                    using (var session = new PdmSession(settings, "default", "cadtest"))
                    {
                        SldWorks sw = null;
                        SwHost host = null;
                        try
                        {
                            await session.Auth.SignInWithTokenAsync(token, default);
                            var vault = session.OpenVault(new NoCadHost(), root);
                            await VaultSetup.CloneAsync(vault, new List<string> { folder }, null, default);
                            await writer.WriteLineAsync("ready");
                            string command;
                            while ((command = await reader.ReadLineAsync()) != null)
                            {
                                var part = await PeerLine(reader);
                                if (command == "lock")
                                {
                                    Check((await vault.CheckOutAsync(new[] { part }, null, default)).Ok, "B checked out the part");
                                    await writer.WriteLineAsync(vault.Me);
                                    continue;
                                }
                                if (sw == null)
                                {
                                    sw = SwSession.Start(exe);
                                    host = new SwHost(sw, Ui) { VaultRoot = root };
                                    vault.Host = host;
                                }
                                var path = vault.Full(part);
                                switch (command)
                                {
                                    case "edit":
                                        host.Open(path);
                                        ChangeDepth((ModelDoc2)sw.ActiveDoc, 0.009);
                                        vault.Host.SaveAll(new[] { path });
                                        var sent = await vault.CheckInAsync(new CheckInRequest { Files = { part }, Comment = "Set the test plate to 9 mm" }, null, default);
                                        Check(sent.Ok && !sent.Queued, "B checked in the 9 mm change");
                                        await writer.WriteLineAsync("ok");
                                        break;
                                    case "refresh":
                                        var result = await vault.GetLatestAsync(null, default);
                                        Check(result.Ok && !result.Queued, "B got latest");
                                        host.Open(path);
                                        Check(HasDepth((ModelDoc2)sw.ActiveDoc, 0.012), "B opened the 12 mm result");
                                        await writer.WriteLineAsync(PreviewQueue.LfsOid(path));
                                        break;
                                    default: throw new InvalidOperationException("Unknown rehearsal step.");
                                }
                            }
                        }
                        finally
                        {
                            try { CloseSolidWorks(sw); }
                            finally { session.Auth.SignOut(); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (pipe.IsConnected) await writer.WriteLineAsync("error: " + ex.Message.Split('\r', '\n')[0]);
                    throw;
                }
            }
        }
    }
}

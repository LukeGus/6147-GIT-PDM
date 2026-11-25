using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Frc6147.Pdm.AddIn.Ui;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;
using SolidWorks.Interop.sldworks;

namespace Frc6147.Pdm.AddIn
{
    // No document or COM object from the main SOLIDWORKS process is passed to the export STA.
    internal sealed class CadExportWorker
    {
        private Task _active;

        public async Task<T> Run<T>(string executable, string snapshot, string path, string vaultRoot,
            Func<SldWorks, SwHost, T> export, CancellationToken ct)
        {
            if (_active != null && !_active.IsCompleted)
                throw new PdmException("The previous SOLIDWORKS export is still shutting down.");

            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _active = completion.Task;
            Process process = null;
            var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SldWorks viewer = null;
                T result = default;
                Exception error = null;
                try
                {
                    viewer = SwSession.Start(executable, id => Volatile.Write(ref process, Process.GetProcessById(id)), shutdown.Token);
                    started.TrySetResult(true);
                    SwHost.OpenSnapshot(viewer, snapshot, path, vaultRoot);
                    shutdown.Token.ThrowIfCancellationRequested();
                    result = export(viewer, new SwHost(viewer, dispatcher));
                }
                catch (Exception ex) { error = ex; }
                finally
                {
                    try { viewer?.ExitApp(); }
                    catch (Exception ex) { Log.Error("Close SOLIDWORKS export session", ex); }
                    try { dispatcher.InvokeShutdown(); }
                    finally
                    {
                        if (error == null) completion.TrySetResult(result);
                        else completion.TrySetException(error);
                    }
                }
            }) { IsBackground = true, Name = "6147 PDM CAD exports" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            var timedOut = false;
            try
            {
                var startup = await Task.WhenAny(completion.Task, started.Task, Task.Delay(TimeSpan.FromSeconds(100), shutdown.Token)).ConfigureAwait(false);
                if (startup == completion.Task || startup == started.Task &&
                    await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromMinutes(8), shutdown.Token)).ConfigureAwait(false) == completion.Task)
                    return await completion.Task.ConfigureAwait(false);

                timedOut = true;
                shutdown.Cancel();
                var child = Volatile.Read(ref process);
                try { if (child != null && !child.HasExited) child.Kill(); }
                catch (Exception ex) { Log.Error("Stop timed-out SOLIDWORKS export session", ex); }
                _ = completion.Task.ContinueWith(t =>
                {
                    _ = t.Exception;
                    process?.Dispose();
                    shutdown.Dispose();
                }, TaskScheduler.Default);
                ct.ThrowIfCancellationRequested();
                throw new PdmException("The separate SOLIDWORKS export session timed out. Retry the export from Done.");
            }
            finally
            {
                if (!timedOut)
                {
                    shutdown.Cancel();
                    process?.Dispose();
                    shutdown.Dispose();
                }
            }
        }

        public static bool SelectFace(SldWorks viewer, string configuration, Func<bool> hasFace)
        {
            viewer.Visible = true;
            var styles = Theme.LoadStyles();
            Theme.AddBrushes(styles, Theme.IsDark);
            var frame = viewer.Frame() as Frame;
            return Ask.SelectFace(configuration, hasFace, new IntPtr(frame?.GetHWndx64() ?? 0), styles);
        }
    }
}

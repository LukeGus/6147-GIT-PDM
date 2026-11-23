using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Frc6147.Pdm.Core.Portal
{
    public sealed class PortalEvent
    {
        public string Type { get; set; } = "";
        public string Repo { get; set; } = "";
        public string User { get; set; }
        public string Path { get; set; }
        public string Number { get; set; }
        public string Text { get; set; }
        public DateTimeOffset Time { get; set; }
    }

    // Listens to /api/events (Server-Sent Events). Reconnects by itself. A dropped stream means offline.
    public sealed class EventStream : IDisposable
    {
        private readonly PortalClient _portal;
        private readonly HttpClient _http;
        private CancellationTokenSource _cts;

        public event Action<bool> ConnectionChanged;
        public event Action<PortalEvent> Received;

        public bool Connected { get; private set; }

        public EventStream(PortalClient portal, HttpClient longPollClient)
        {
            _portal = portal;
            _http = longPollClient;
        }

        public void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            Task.Run(() => Loop(ct));
        }

        public void Stop()
        {
            _cts?.Cancel();
            _cts = null;
            SetConnected(false);
        }

        public void Dispose() => Stop();

        private async Task Loop(CancellationToken ct)
        {
            var wait = 2;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ReadOnce(ct).ConfigureAwait(false);
                    wait = 2;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Auth.SignInNeededException) { SetConnected(false); wait = 30; }
                catch (Exception ex)
                {
                    Log.Info("Live events dropped: " + ex.GetType().Name + " " + ex.Message);
                }
                SetConnected(false);
                try { await Task.Delay(TimeSpan.FromSeconds(wait), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                wait = Math.Min(wait * 2, 30);
            }
        }

        private async Task ReadOnce(CancellationToken ct)
        {
            var req = await _portal.Request(HttpMethod.Get, "/events", ct).ConfigureAwait(false);
            req.Headers.Accept.ParseAdd("text/event-stream");
            using (var r = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (r.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new Auth.SignInNeededException();
                r.EnsureSuccessStatusCode();
                using (var s = await r.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var reader = new StreamReader(s, Encoding.UTF8))
                {
                    var data = new StringBuilder();
                    string type = null;
                    while (!ct.IsCancellationRequested)
                    {
                        // The server pings every 25 s. Nothing for 70 s means the line is dead.
                        var readTask = reader.ReadLineAsync();
                        var done = await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromSeconds(70), ct)).ConfigureAwait(false);
                        if (done != readTask) throw new IOException("no ping from the server");
                        var line = readTask.Result;
                        if (line == null) return;
                        if (line.Length == 0)
                        {
                            if (data.Length > 0) Dispatch(type, data.ToString());
                            data.Clear();
                            type = null;
                            continue;
                        }
                        if (line.StartsWith("event:")) type = line.Substring(6).Trim();
                        else if (line.StartsWith("data:")) data.Append(line.Substring(5).TrimStart());
                    }
                }
            }
        }

        private void Dispatch(string type, string json)
        {
            PortalEvent e;
            try { e = JsonSerializer.Deserialize<PortalEvent>(json, PdmSettings.Json); }
            catch (JsonException) { return; }
            if (e == null) return;
            if (string.IsNullOrEmpty(e.Type)) e.Type = type ?? "";
            SetConnected(true);
            if (e.Type == "ping" || e.Type == "hello") return;
            try { Received?.Invoke(e); } catch (Exception ex) { Log.Error("Event handler", ex); }
        }

        private void SetConnected(bool on)
        {
            if (Connected == on) return;
            Connected = on;
            Log.Info(on ? "Live events connected" : "Live events off");
            try { ConnectionChanged?.Invoke(on); } catch (Exception ex) { Log.Error("Connection handler", ex); }
        }
    }
}

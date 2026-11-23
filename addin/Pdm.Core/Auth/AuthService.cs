using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Frc6147.Pdm.Core.Auth
{
    public sealed class AuthConfig
    {
        public string GiteaUrl { get; set; } = "";
        public string AuthorizeUrl { get; set; } = "";
        public string TokenUrl { get; set; } = "";
        public string AddinClientId { get; set; } = "";
        public string AddinRedirect { get; set; } = "";
        public string Scopes { get; set; } = "";
    }

    public sealed class SignInNeededException : PdmException
    {
        public SignInNeededException() : base("Sign in to the 6147 PDM first.") { }
        public SignInNeededException(string message) : base(message) { }
    }

    // Gitea OAuth2 for a public client: loopback redirect on any port, PKCE S256, refresh before expiry.
    public sealed class AuthService
    {
        private readonly PdmSettings _s;
        private readonly ITokenStore _store;
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private TokenSet _cached;

        public AuthService(PdmSettings settings, ITokenStore store, HttpClient http)
        {
            _s = settings;
            _store = store;
            _http = http;
        }

        public TokenSet Current => _cached ?? (_cached = _store.Load());

        public bool SignedIn => Current != null && !string.IsNullOrEmpty(Current.AccessToken);

        public async Task<AuthConfig> GetConfigAsync(CancellationToken ct)
        {
            var url = _s.PortalUrl.TrimEnd('/') + "/api/auth/config";
            using (var r = await Send(new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false))
            {
                if (!r.IsSuccessStatusCode) throw new PdmException("The server did not answer the sign in setup (" + (int)r.StatusCode + ").");
                return JsonSerializer.Deserialize<AuthConfig>(await r.Content.ReadAsStringAsync().ConfigureAwait(false), PdmSettings.Json);
            }
        }

        // Opens the browser on Gitea's sign in page and waits for it to come back to us.
        public async Task<TokenSet> SignInAsync(Action<string> openBrowser, CancellationToken ct)
        {
            var cfg = await GetConfigAsync(ct).ConfigureAwait(false);
            var verifier = Pkce.Verifier();
            var state = Pkce.Verifier().Substring(0, 32);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var redirect = Pkce.RedirectWithPort(cfg.AddinRedirect, port);
                var url = cfg.AuthorizeUrl +
                          "?client_id=" + Uri.EscapeDataString(cfg.AddinClientId) +
                          "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                          "&response_type=code" +
                          "&state=" + state +
                          "&code_challenge=" + Pkce.Challenge(verifier) +
                          "&code_challenge_method=S256" +
                          "&scope=" + Uri.EscapeDataString(cfg.Scopes);
                Log.Info("Sign in: waiting on " + redirect);
                openBrowser(url);
                var query = await LoopbackServer.WaitForCallbackAsync(listener, ct).ConfigureAwait(false);
                if (query.TryGetValue("error", out var err)) throw new PdmException("Sign in was cancelled (" + err + ").");
                if (!query.TryGetValue("state", out var gotState) || gotState != state)
                    throw new PdmException("Sign in did not match. Try again.");
                if (!query.TryGetValue("code", out var code)) throw new PdmException("Sign in did not return a code. Try again.");
                var tokens = await TokenRequest(cfg, new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["client_id"] = cfg.AddinClientId,
                    ["code_verifier"] = verifier,
                    ["redirect_uri"] = redirect,
                }, ct).ConfigureAwait(false);
                return await Finish(tokens, ct).ConfigureAwait(false);
            }
            finally { listener.Stop(); }
        }

        // For pdm.exe and tests: a Gitea access token made by hand. It does not expire.
        public Task<TokenSet> SignInWithTokenAsync(string token, CancellationToken ct) =>
            Finish(new TokenSet { AccessToken = token.Trim() }, ct);

        public void SignOut()
        {
            _store.Delete();
            _cached = null;
        }

        // A token that is good for at least 2 more minutes. Refreshes when needed.
        public async Task<TokenSet> GetValidAsync(CancellationToken ct)
        {
            var t = Current;
            if (t == null || string.IsNullOrEmpty(t.AccessToken)) throw new SignInNeededException();
            if (t.ExpiresAt == null || t.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return t;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                t = _cached = _store.Load();
                if (t == null) throw new SignInNeededException();
                if (t.ExpiresAt == null || t.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return t;
                if (string.IsNullOrEmpty(t.RefreshToken)) throw new SignInNeededException("Your sign in ran out. Sign in again.");
                var cfg = await GetConfigAsync(ct).ConfigureAwait(false);
                TokenSet fresh;
                try
                {
                    fresh = await TokenRequest(cfg, new Dictionary<string, string>
                    {
                        ["grant_type"] = "refresh_token",
                        ["refresh_token"] = t.RefreshToken,
                        ["client_id"] = cfg.AddinClientId,
                    }, ct).ConfigureAwait(false);
                }
                catch (PdmException ex) when (!(ex is OfflineException))
                {
                    Log.Warn("Refresh failed: " + ex.Message);
                    throw new SignInNeededException("Your sign in ran out. Sign in again.");
                }
                fresh.Login = t.Login;
                fresh.FullName = t.FullName;
                _store.Save(fresh);
                _cached = fresh;
                Log.Info("Sign in refreshed for " + t.Login);
                return fresh;
            }
            finally { _gate.Release(); }
        }

        private async Task<TokenSet> Finish(TokenSet tokens, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, _s.GiteaUrl.TrimEnd('/') + "/api/v1/user");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            using (var r = await Send(req, ct).ConfigureAwait(false))
            {
                if (!r.IsSuccessStatusCode) throw new PdmException("The server did not accept the sign in (" + (int)r.StatusCode + ").");
                using (var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false)))
                {
                    tokens.Login = doc.RootElement.GetProperty("login").GetString();
                    tokens.FullName = doc.RootElement.TryGetProperty("full_name", out var fn) ? fn.GetString() ?? "" : "";
                }
            }
            // The portal says if this person is on the team.
            var me = new HttpRequestMessage(HttpMethod.Get, _s.PortalUrl.TrimEnd('/') + "/api/me");
            me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            using (var r = await Send(me, ct).ConfigureAwait(false))
            {
                if (r.StatusCode == HttpStatusCode.Forbidden || r.StatusCode == HttpStatusCode.Unauthorized)
                    throw new PdmException("Your account is not on the 6147 team. Ask an admin to add you.");
            }
            _store.Save(tokens);
            _cached = tokens;
            Log.Info("Signed in as " + tokens.Login);
            return tokens;
        }

        private async Task<TokenSet> TokenRequest(AuthConfig cfg, Dictionary<string, string> form, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, cfg.TokenUrl) { Content = new FormUrlEncodedContent(form) };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using (var r = await Send(req, ct).ConfigureAwait(false))
            {
                var body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!r.IsSuccessStatusCode) throw new PdmException("The server refused the sign in (" + (int)r.StatusCode + ").");
                using (var doc = JsonDocument.Parse(body))
                {
                    var root = doc.RootElement;
                    var t = new TokenSet
                    {
                        AccessToken = root.GetProperty("access_token").GetString(),
                        RefreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
                    };
                    if (root.TryGetProperty("expires_in", out var ei) && ei.TryGetInt32(out var secs))
                        t.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(secs);
                    return t;
                }
            }
        }

        private async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            try { return await _http.SendAsync(req, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) { throw new OfflineException(ex); }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new OfflineException(ex); }
        }
    }

    public sealed class OfflineException : PdmException
    {
        public OfflineException(Exception inner) : base(Git.GitException.CouldNotReach, inner) { }
    }

    public static class Pkce
    {
        public static string Verifier()
        {
            var b = new byte[48];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return B64Url(b);
        }

        public static string Challenge(string verifier)
        {
            using (var sha = SHA256.Create()) return B64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // http://127.0.0.1/callback becomes http://127.0.0.1:<port>/callback
        public static string RedirectWithPort(string redirect, int port)
        {
            var u = new UriBuilder(redirect) { Port = port };
            return u.Uri.GetLeftPart(UriPartial.Path);
        }
    }

    // A tiny HTTP server on 127.0.0.1 for the one sign in callback. No http.sys, so no admin and no URL reservation.
    public static class LoopbackServer
    {
        public static async Task<Dictionary<string, string>> WaitForCallbackAsync(TcpListener listener, CancellationToken ct)
        {
            using (ct.Register(listener.Stop))
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                    catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                    using (client)
                    {
                        var stream = client.GetStream();
                        var line = await ReadRequestLine(stream).ConfigureAwait(false);
                        // GET /callback?code=...&state=... HTTP/1.1
                        var parts = line?.Split(' ');
                        if (parts == null || parts.Length < 2 || parts[0] != "GET" || !parts[1].StartsWith("/callback"))
                        {
                            await Respond(stream, 404, "Not found.").ConfigureAwait(false);
                            continue;
                        }
                        var q = ParseQuery(parts[1]);
                        var ok = q.ContainsKey("code");
                        await Respond(stream, 200, ok
                            ? "You are signed in to the 6147 PDM. You can close this tab and go back to SOLIDWORKS."
                            : "Sign in did not finish. Go back to SOLIDWORKS and try again.").ConfigureAwait(false);
                        return q;
                    }
                }
            }
        }

        public static Dictionary<string, string> ParseQuery(string pathAndQuery)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            var i = pathAndQuery.IndexOf('?');
            if (i < 0) return d;
            foreach (var pair in pathAndQuery.Substring(i + 1).Split('&'))
            {
                if (pair.Length == 0) continue;
                var eq = pair.IndexOf('=');
                var k = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                var v = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                d[k] = v;
            }
            return d;
        }

        private static async Task<string> ReadRequestLine(Stream s)
        {
            var buf = new byte[8192];
            var total = 0;
            while (total < buf.Length)
            {
                var n = await s.ReadAsync(buf, total, buf.Length - total).ConfigureAwait(false);
                if (n == 0) break;
                total += n;
                var text = Encoding.ASCII.GetString(buf, 0, total);
                if (text.Contains("\r\n\r\n")) return text.Substring(0, text.IndexOf("\r\n", StringComparison.Ordinal));
            }
            var all = Encoding.ASCII.GetString(buf, 0, total);
            var end = all.IndexOf("\r\n", StringComparison.Ordinal);
            return end < 0 ? all : all.Substring(0, end);
        }

        private static async Task Respond(Stream s, int code, string message)
        {
            var html = "<!doctype html><html><head><meta charset=\"utf-8\"><title>6147 PDM</title></head>" +
                       "<body style=\"font-family:Segoe UI,system-ui,sans-serif;background:#1a1917;color:#eeede8;padding:32px;font-size:14px\">" +
                       "<p>" + WebUtility.HtmlEncode(message) + "</p></body></html>";
            var body = Encoding.UTF8.GetBytes(html);
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + (code == 200 ? " OK" : " Not Found") +
                "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
            await s.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
            await s.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            await s.FlushAsync().ConfigureAwait(false);
        }
    }
}

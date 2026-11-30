using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core.Auth;

namespace Frc6147.Pdm.Core.Portal
{
    public sealed class FileSummary
    {
        public long Id { get; set; }
        public string Path { get; set; } = "";
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Number { get; set; }
        public string Description { get; set; }
        public string State { get; set; } = "";
        public string Revision { get; set; }
        public bool Deleted { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    public sealed class SearchHit
    {
        public FileSummary File { get; set; }
    }

    public sealed class TreeFolder
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public int Files { get; set; }
    }

    public sealed class TreeFile
    {
        public FileSummary File { get; set; }
        public string CheckedOutBy { get; set; }
        public DateTimeOffset? CheckedOutAt { get; set; }
        public string PreviewOid { get; set; }
    }

    public sealed class TreeDto
    {
        public string Path { get; set; } = "";
        public List<TreeFolder> Folders { get; set; } = new List<TreeFolder>();
        public List<TreeFile> Files { get; set; } = new List<TreeFile>();
    }

    public sealed class LibraryItem
    {
        public FileSummary File { get; set; }
        public string Group { get; set; } = "";
        public string Category { get; set; } = "";
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string VendorPn { get; set; }
        public string Material { get; set; }
        public string Source { get; set; }
        public string PreviewOid { get; set; }
    }

    // A part someone asked to add to the library, from the website or the add-in.
    public sealed class LibraryRequest
    {
        public long Id { get; set; }
        public string Status { get; set; } = "";
        public string Vendor { get; set; } = "";
        public string VendorPn { get; set; } = "";
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string Material { get; set; }
        public string SourcePage { get; set; }
        public string Url { get; set; }
        public string FileName { get; set; }
        public string RequestedBy { get; set; } = "";
        public string ClaimedBy { get; set; }
        public string Error { get; set; }
    }

    public sealed class ShopGroup
    {
        public string Process { get; set; }
        public List<ShopJob> Items { get; set; }
    }

    public sealed class ShopJob
    {
        public long? FileId { get; set; }
        public long ReleaseId { get; set; }
        public string PackageStatus { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Revision { get; set; }
        public string ReleasedBy { get; set; }
        public string Commit { get; set; }
        public string Path { get; set; }
        public bool Made { get; set; }
        public List<string> DrawingPaths { get; set; }
    }

    public sealed class ReferenceRow
    {
        public string Path { get; set; }
        public string Configuration { get; set; }
        public int? Quantity { get; set; }
        public int Level { get; set; }
        public bool Missing { get; set; }
    }

    public sealed class VersionDto
    {
        public string Path { get; set; }
        public string Commit { get; set; } = "";
        public string Author { get; set; } = "";
        public string Comment { get; set; } = "";
        public DateTimeOffset Date { get; set; }
        public string LfsOid { get; set; }
        public string MetaError { get; set; }
    }

    public sealed class ReleaseInfo
    {
        public string PackageStatus { get; set; }
        public long Id { get; set; }
        public string Revision { get; set; }
        public string Commit { get; set; }
        public string Number { get; set; }
        public string Path { get; set; }
        public List<ShopFileInfo> ShopFiles { get; set; } = new List<ShopFileInfo>();
        public List<string> DrawingPaths { get; set; } = new List<string>();
    }

    public sealed class ShopFileInfo
    {
        public string Name { get; set; }
        public string Sha256 { get; set; }
    }

    public sealed class DeletedFile
    {
        public string Path { get; set; }
        public string DeletedInCommit { get; set; }
        public string RestoreFromCommit { get; set; }
    }

    public sealed class FileDetail
    {
        public FileSummary File { get; set; }
        public VersionDto Latest { get; set; }
        public string RevisingBy { get; set; }
        public DateTimeOffset? RevisingSince { get; set; }
        public List<string> Previews { get; set; } = new List<string>();
    }

    public sealed class MeDto
    {
        public string Login { get; set; } = "";
        public string FullName { get; set; } = "";
        public bool Team { get; set; }
        public bool Admin { get; set; }
    }

    // Server state the portal knows and Git does not: released, revising.
    public sealed class PortalFileState
    {
        public string State { get; set; } = "WorkInProgress";
        public string Revision { get; set; }
        public string Number { get; set; }
        public string Description { get; set; }
        public long Id { get; set; }
    }

    // Talks to the 6147 portal API with the Gitea token as Bearer.
    public sealed class PortalClient
    {
        public const string ClientHeader = "X-Pdm-Client";
        private readonly PdmSettings _s;
        private readonly AuthService _auth;
        private readonly HttpClient _http;
        private readonly HttpClient _uploads;
        private readonly string _client;

        public PortalClient(PdmSettings s, AuthService auth, HttpClient http, string client, HttpClient uploads = null)
        {
            _s = s;
            _auth = auth;
            _http = http;
            _uploads = uploads ?? http;
            _client = client;
        }

        public string Base => _s.PortalUrl.TrimEnd('/') + "/api";

        public static string ClientName(string kind) =>
            kind + "/" + BuildVersion;

        public static string BuildVersion => typeof(PortalClient).Assembly.GetName().Version.ToString(3);

        private sealed class AddinPolicy
        {
            public string MinimumVersion { get; set; }
        }

        public async Task<string> CheckAddinVersionAsync(CancellationToken ct)
        {
            try
            {
                using (var response = await _http.GetAsync(Base + "/addin", ct).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    var policy = JsonSerializer.Deserialize<AddinPolicy>(
                        await response.Content.ReadAsStringAsync().ConfigureAwait(false), PdmSettings.Json);
                    if (Version.TryParse(policy?.MinimumVersion, out var minimum) && Version.Parse(BuildVersion) < minimum)
                        return "Update 6147 PDM to version " + minimum + " or newer before checking in.";
                    return null;
                }
            }
            catch (HttpRequestException) { return null; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (JsonException) { return null; }
        }

        public async Task<HttpRequestMessage> Request(HttpMethod m, string path, CancellationToken ct)
        {
            var t = await _auth.GetValidAsync(ct).ConfigureAwait(false);
            var req = new HttpRequestMessage(m, Base + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t.AccessToken);
            req.Headers.TryAddWithoutValidation(ClientHeader, _client);
            return req;
        }

        public async Task<T> GetAsync<T>(string path, CancellationToken ct)
        {
            using (var r = await Send(await Request(HttpMethod.Get, path, ct).ConfigureAwait(false), ct).ConfigureAwait(false))
            {
                if (r.StatusCode == HttpStatusCode.NotFound) return default(T);
                await Ensure(r).ConfigureAwait(false);
                return JsonSerializer.Deserialize<T>(await r.Content.ReadAsStringAsync().ConfigureAwait(false), PdmSettings.Json);
            }
        }

        public Task<MeDto> MeAsync(CancellationToken ct) => GetAsync<MeDto>("/me", ct);

        public async Task<T> PostAsync<T>(string path, object data, CancellationToken ct)
        {
            using (var req = await Request(HttpMethod.Post, path, ct).ConfigureAwait(false))
            {
                req.Content = new StringContent(JsonSerializer.Serialize(data, PdmSettings.Json), System.Text.Encoding.UTF8, "application/json");
                using (var response = await Send(req, ct).ConfigureAwait(false))
                {
                    await Ensure(response).ConfigureAwait(false);
                    return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync().ConfigureAwait(false), PdmSettings.Json);
                }
            }
        }

        public async Task UploadShopAsync(long release, string file, CancellationToken ct)
        {
            using (var req = await Request(HttpMethod.Put, "/releases/" + release + "/done/" + Uri.EscapeDataString(Path.GetFileName(file)), ct).ConfigureAwait(false))
            using (var stream = File.OpenRead(file))
            {
                req.Content = new StreamContent(stream);
                using (var response = await SendUpload(req, ct).ConfigureAwait(false)) await Ensure(response).ConfigureAwait(false);
            }
        }

        public Task<List<LibraryRequest>> LibraryRequestsAsync(CancellationToken ct) =>
            GetAsync<List<LibraryRequest>>("/library/requests" + RepoArg("?"), ct);

        public Task<LibraryRequest> CreateLibraryRequestAsync(Vault.LibraryImportRequest r, CancellationToken ct) =>
            PostAsync<LibraryRequest>("/library/requests", new
            {
                repo = _s.Repo, vendor = r.Vendor, vendorPn = r.VendorPn, name = r.Name, category = r.Category,
                material = r.Material, sourcePage = r.SourcePage, url = string.IsNullOrWhiteSpace(r.File) ? r.Url : null,
            }, ct);

        public async Task UploadLibraryRequestFileAsync(long id, string file, CancellationToken ct)
        {
            var path = "/library/requests/" + id + "/file?name=" + Uri.EscapeDataString(Path.GetFileName(file));
            using (var req = await Request(HttpMethod.Put, path, ct).ConfigureAwait(false))
            using (var stream = File.OpenRead(file))
            {
                req.Content = new StreamContent(stream);
                using (var response = await SendUpload(req, ct).ConfigureAwait(false)) await Ensure(response).ConfigureAwait(false);
            }
        }

        public async Task DownloadLibraryRequestFileAsync(long id, string destination, CancellationToken ct)
        {
            using (var req = await Request(HttpMethod.Get, "/library/requests/" + id + "/file", ct).ConfigureAwait(false))
            using (var response = await SendUpload(req, ct).ConfigureAwait(false))
            {
                await Ensure(response).ConfigureAwait(false);
                using (var output = File.Create(destination))
                    await response.Content.CopyToAsync(output).ConfigureAwait(false);
            }
        }

        public Task<LibraryRequest> ClaimLibraryRequestAsync(long id, CancellationToken ct) =>
            PostAsync<LibraryRequest>("/library/requests/" + id + "/claim", new { }, ct);

        public Task<LibraryRequest> FinishLibraryRequestAsync(long id, string path, string error, CancellationToken ct) =>
            PostAsync<LibraryRequest>("/library/requests/" + id + "/finish", new { path, error }, ct);

        public async Task DeleteLibraryRequestAsync(long id, CancellationToken ct)
        {
            using (var req = await Request(HttpMethod.Delete, "/library/requests/" + id, ct).ConfigureAwait(false))
            using (var response = await Send(req, ct).ConfigureAwait(false))
                await Ensure(response).ConfigureAwait(false);
        }

        public Task<List<VersionDto>> HistoryAsync(long id, CancellationToken ct) =>
            GetAsync<List<VersionDto>>("/files/" + id + "/history", ct);

        public Task<List<DeletedFile>> DeletedAsync(CancellationToken ct) =>
            GetAsync<List<DeletedFile>>("/deleted" + RepoArg("?"), ct);

        public async Task<byte[]> PreviewAsync(string oid, CancellationToken ct)
        {
            if (oid == null || !System.Text.RegularExpressions.Regex.IsMatch(oid, "^[0-9a-f]{64}$")) return null;
            using (var req = await Request(HttpMethod.Get, "/blobs/" + oid + "/preview.png", ct).ConfigureAwait(false))
            using (var response = await Send(req, ct).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                await Ensure(response).ConfigureAwait(false);
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        public Task<List<ReferenceRow>> ReferencesAsync(long id, bool bom, CancellationToken ct) =>
            GetAsync<List<ReferenceRow>>("/files/" + id + (bom ? "/bom" : "/where-used"), ct);

        public Task<List<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
            GetAsync<List<SearchHit>>("/search?q=" + Uri.EscapeDataString(query) + "&limit=50" + RepoArg("&"), ct);

        public async Task PackageStatusAsync(long releaseId, Dictionary<string, string> files, CancellationToken ct)
        {
            var suffix = files == null ? "failed" : "complete";
            using (var req = await Request(HttpMethod.Post, "/releases/" + releaseId + "/done/" + suffix, ct).ConfigureAwait(false))
            {
                if (files != null)
                    req.Content = new StringContent(JsonSerializer.Serialize(new { files }, PdmSettings.Json),
                        System.Text.Encoding.UTF8, "application/json");
                using (var res = await Send(req, ct).ConfigureAwait(false))
                    await Ensure(res).ConfigureAwait(false);
            }
        }

        public Task<List<ShopGroup>> ShopAsync(CancellationToken ct) =>
            GetAsync<List<ShopGroup>>("/done" + RepoArg("?"), ct);

        public Task<List<Vault.LockInfo>> LocksAsync(CancellationToken ct) =>
            GetAsync<List<Vault.LockInfo>>("/locks" + RepoArg("?"), ct);

        public Task BreakCheckoutAsync(string id, string reason, CancellationToken ct) =>
            PostAsync<JsonElement>("/locks/" + Uri.EscapeDataString(id) + "/break" + RepoArg("?"), new { reason }, ct);

        public Task<JsonElement> CreateFolderAsync(string parent, string name, CancellationToken ct) =>
            PostAsync<JsonElement>("/folders", new { repo = _s.Repo, parent, name }, ct);

        public Task<JsonElement> DeleteEmptyFolderAsync(string path, CancellationToken ct) =>
            PostAsync<JsonElement>("/folders/delete", new { repo = _s.Repo, path }, ct);

        private string _libraryTag;
        private List<LibraryItem> _library;

        // Every library part. Asks with the last ETag, so an unchanged list costs one small request.
        public async Task<List<LibraryItem>> LibraryAsync(CancellationToken ct)
        {
            using (var req = await Request(HttpMethod.Get, "/library" + RepoArg("?"), ct).ConfigureAwait(false))
            {
                var tag = _libraryTag;
                var cached = _library;
                if (tag != null && cached != null) req.Headers.TryAddWithoutValidation("If-None-Match", tag);
                using (var r = await Send(req, ct).ConfigureAwait(false))
                {
                    if (r.StatusCode == HttpStatusCode.NotModified && cached != null) return cached;
                    await Ensure(r).ConfigureAwait(false);
                    var list = JsonSerializer.Deserialize<List<LibraryItem>>(await r.Content.ReadAsStringAsync().ConfigureAwait(false),
                        PdmSettings.Json) ?? new List<LibraryItem>();
                    _library = list;
                    _libraryTag = r.Headers.ETag?.ToString();
                    return list;
                }
            }
        }

        public Task<TreeDto> TreeAsync(string folder, CancellationToken ct) =>
            GetAsync<TreeDto>("/tree?path=" + Uri.EscapeDataString(folder ?? "") + RepoArg("&"), ct);

        public Task<FileDetail> FileByPathAsync(string vaultPath, CancellationToken ct) =>
            GetAsync<FileDetail>("/files/by-path?path=" + Uri.EscapeDataString(vaultPath) + RepoArg("&"), ct);

        public async Task<int> ActiveSeasonAsync(CancellationToken ct) =>
            (await GetAsync<JsonElement>("/season", ct).ConfigureAwait(false)).GetProperty("season").GetInt32();

        // Next free part number for a subsystem (kind is part or assembly). The portal keeps it for this person for a few days.
        public async Task<string> ReserveNumberAsync(string subsystem, string kind, string description, CancellationToken ct, int? season = null)
        {
            var req = await Request(HttpMethod.Post, "/numbers", ct).ConfigureAwait(false);
            req.Content = new StringContent(JsonSerializer.Serialize(new { subsystem, kind, description, season }, PdmSettings.Json),
                System.Text.Encoding.UTF8, "application/json");
            using (var r = await Send(req, ct).ConfigureAwait(false))
            {
                await Ensure(r).ConfigureAwait(false);
                using (var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false)))
                    return doc.RootElement.GetProperty("number").GetString();
            }
        }

        public async Task RefreshLocksAsync(CancellationToken ct)
        {
            using (var r = await Send(await Request(HttpMethod.Post, "/locks/refresh" + RepoArg("?"), ct).ConfigureAwait(false), ct).ConfigureAwait(false))
                await Ensure(r).ConfigureAwait(false);
        }

        // Returns false when the portal has not indexed that version yet (404), so the caller can try later.
        public async Task<bool> UploadPreviewAsync(string oid, string name, string file, CancellationToken ct)
        {
            using (var req = await Request(HttpMethod.Put, "/blobs/" + oid + "/" + name, ct).ConfigureAwait(false))
            using (var fs = File.OpenRead(file))
            {
                req.Content = new StreamContent(fs);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue(name.EndsWith(".png") ? "image/png" : "model/gltf-binary");
                using (var r = await SendUpload(req, ct).ConfigureAwait(false))
                {
                    if (r.StatusCode == HttpStatusCode.NotFound) return false;
                    await Ensure(r).ConfigureAwait(false);
                    return true;
                }
            }
        }

        // Released and revising files, walking the portal's folder tree from the top.
        public async Task<Dictionary<string, PortalFileState>> FileStatesAsync(CancellationToken ct)
        {
            var result = new Dictionary<string, PortalFileState>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            queue.Enqueue("");
            var seen = 0;
            while (queue.Count > 0 && seen < 2000)
            {
                var batch = new List<string>();
                while (queue.Count > 0 && batch.Count < 6) batch.Add(queue.Dequeue());
                var trees = await Task.WhenAll(batch.Select(f => TreeAsync(f, ct))).ConfigureAwait(false);
                foreach (var t in trees.Where(t => t != null))
                {
                    seen++;
                    foreach (var f in t.Files)
                        result[f.File.Path] = new PortalFileState
                        {
                            State = f.File.State, Revision = f.File.Revision, Number = f.File.Number,
                            Description = f.File.Description, Id = f.File.Id,
                        };
                    foreach (var sub in t.Folders.Where(x => x.Files > 0)) queue.Enqueue(sub.Path);
                }
            }
            return result;
        }

        private string RepoArg(string sep) => sep + "repo=" + Uri.EscapeDataString(_s.Repo);

        private async Task<HttpResponseMessage> SendUpload(HttpRequestMessage req, CancellationToken ct)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(10));
                try { return await Send(req, timeout.Token, _uploads).ConfigureAwait(false); }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new OfflineException(ex); }
            }
        }

        private async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct, HttpClient client = null)
        {
            try { return await (client ?? _http).SendAsync(req, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) { throw new OfflineException(ex); }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new OfflineException(ex); }
        }

        private static async Task Ensure(HttpResponseMessage r)
        {
            if (r.IsSuccessStatusCode) return;
            if (r.StatusCode == HttpStatusCode.Unauthorized) throw new SignInNeededException("Your sign in ran out. Sign in again.");
            var body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
            string detail = null;
            try
            {
                using (var doc = JsonDocument.Parse(body))
                    if (doc.RootElement.TryGetProperty("detail", out var d)) detail = d.GetString();
            }
            catch (JsonException) { }
            throw new PdmException(detail ?? "The portal answered with an error (" + (int)r.StatusCode + ").");
        }
    }
}

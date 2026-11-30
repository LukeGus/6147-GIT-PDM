using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.Tests
{
    public class PortalPanelTests
    {
        private sealed class Reply : HttpMessageHandler
        {
            public Func<HttpRequestMessage, HttpResponseMessage> Respond;
            public Func<HttpRequestMessage, Task<HttpResponseMessage>> RespondAsync;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                RespondAsync?.Invoke(request) ?? Task.FromResult(Respond(request));
        }

        private static PortalClient Client(HttpClient http)
        {
            var settings = new PdmSettings { PortalUrl = "http://localhost", Repo = "test" };
            var auth = new AuthService(settings, new MemoryTokenStore(new TokenSet { Login = "student", AccessToken = "test" }), http);
            return new PortalClient(settings, auth, http, "test");
        }

        [Theory]
        [InlineData(false, "/api/files/9/where-used")]
        [InlineData(true, "/api/files/9/bom")]
        public async Task ReferenceRowsKeepExactFileConfigurationAndQuantity(bool bom, string endpoint)
        {
            using (var http = new HttpClient(new Reply { Respond = req =>
            {
                Assert.Equal(endpoint, req.RequestUri.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "[{\"path\":\"Robot/Plate.SLDPRT\",\"configuration\":\"Thick\",\"quantity\":2}]") };
            }}))
            {
                var row = Assert.Single(await Client(http).ReferencesAsync(9, bom, default));
                Assert.Equal("Robot/Plate.SLDPRT", row.Path);
                Assert.Equal("Thick", row.Configuration);
                Assert.Equal(2, row.Quantity);
            }
        }

        [Fact]
        public async Task LibraryPreviewUsesTheExactFileContentIdAndAcceptsMissingImage()
        {
            var oid = new string('a', 64);
            using (var http = new HttpClient(new Reply { Respond = req =>
            {
                Assert.Equal("/api/blobs/" + oid + "/preview.png", req.RequestUri.AbsolutePath);
                Assert.Equal("Bearer", req.Headers.Authorization.Scheme);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }}))
                Assert.Null(await Client(http).PreviewAsync(oid, default));
        }

        [Fact]
        public async Task LibraryListIsReusedWhenTheServerSaysNotModified()
        {
            var calls = 0;
            using (var http = new HttpClient(new Reply { Respond = req =>
            {
                calls++;
                Assert.Equal("/api/library", req.RequestUri.AbsolutePath);
                if (calls == 2)
                {
                    Assert.Equal("W/\"abc\"", string.Join(",", req.Headers.IfNoneMatch));
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                }
                var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "[{\"file\":{\"id\":3,\"path\":\"Library/Electronics/Motors/x.SLDPRT\",\"kind\":\"part\"},\"group\":\"Electronics\"," +
                    "\"category\":\"Motors\",\"vendor\":\"CTRE\",\"vendorPn\":\"WCP-0940\",\"source\":\"https://example.com/p\"}]") };
                res.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"abc\"", true);
                return res;
            }}))
            {
                var client = Client(http);
                var first = Assert.Single(await client.LibraryAsync(default));
                Assert.Equal("Motors", first.Category);
                Assert.Equal("WCP-0940", first.VendorPn);
                var again = await client.LibraryAsync(default);
                Assert.Same(first, Assert.Single(again));
                Assert.Equal(2, calls);
            }
        }

        [Fact]
        public async Task LibraryRequestCallsUseTheQueueRoutes()
        {
            var seen = new List<string>();
            using (var http = new HttpClient(new Reply { RespondAsync = async req =>
            {
                var body = req.Content == null ? "" : await req.Content.ReadAsStringAsync();
                seen.Add(req.Method + " " + req.RequestUri.PathAndQuery + " " + body);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "{\"id\":5,\"status\":\"working\",\"vendor\":\"CTRE\",\"vendorPn\":\"WCP-0940\",\"name\":\"Kraken X60\",\"category\":\"Electronics/Motors\",\"fileName\":\"k.step\"}") };
            }}))
            {
                var client = Client(http);
                var file = Path.Combine(Path.GetTempPath(), "pdm-req-" + Guid.NewGuid().ToString("n") + ".step");
                File.WriteAllText(file, "ISO-10303-21;");
                try
                {
                    var made = await client.CreateLibraryRequestAsync(new LibraryImportRequest
                    {
                        Vendor = "CTRE", VendorPn = "WCP-0940", Name = "Kraken X60", Category = "Electronics/Motors", File = file, Url = "https://x.example/k.step",
                    }, default);
                    Assert.Equal(5, made.Id);
                    await client.UploadLibraryRequestFileAsync(5, file, default);
                    Assert.Equal("working", (await client.ClaimLibraryRequestAsync(5, default)).Status);
                    await client.FinishLibraryRequestAsync(5, "Library/Electronics/Motors/x.SLDPRT", null, default);
                }
                finally { File.Delete(file); }
            }
            Assert.StartsWith("POST /api/library/requests ", seen[0]);
            Assert.Contains("\"vendorPn\": \"WCP-0940\"", seen[0]);
            Assert.DoesNotContain("x.example", seen[0]);
            Assert.StartsWith("PUT /api/library/requests/5/file?name=pdm-req-", seen[1]);
            Assert.Contains("ISO-10303-21;", seen[1]);
            Assert.StartsWith("POST /api/library/requests/5/claim ", seen[2]);
            Assert.StartsWith("POST /api/library/requests/5/finish ", seen[3]);
            Assert.Contains("\"path\": \"Library/Electronics/Motors/x.SLDPRT\"", seen[3]);
            Assert.DoesNotContain("error", seen[3]);
        }

        [Fact]
        public async Task UploadingAPreviewKeepsPreviewsFromANewCheckIn()
        {
            var work = Path.Combine(Path.GetTempPath(), "pdm-preview-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(work);
            try
            {
                var png = Path.Combine(work, "preview.png");
                File.WriteAllText(png, "test image");
                var queue = new PreviewQueue(work);
                queue.Add(new string('a', 64), "First.SLDPRT", new Previews { Png = png });
                var uploadBegan = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var finish = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (var http = new HttpClient(new Reply { RespondAsync = _ => { uploadBegan.SetResult(true); return finish.Task; } }))
                {
                    var uploading = queue.FlushAsync(Client(http), default);
                    await uploadBegan.Task;
                    new PreviewQueue(work).Add(new string('b', 64), "Second.SLDPRT", new Previews { Png = png });
                    finish.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
                    Assert.Equal(1, await uploading);
                }
                Assert.Equal("Second.SLDPRT", Assert.Single(queue.Pending()).Path);
            }
            finally { Directory.Delete(work, true); }
        }
    }
}

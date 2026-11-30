using System;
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

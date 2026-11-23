using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Portal;

namespace Frc6147.Pdm.Tests
{
    public class PortalPanelTests
    {
        private sealed class Reply : HttpMessageHandler
        {
            public Func<HttpRequestMessage, HttpResponseMessage> Respond;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                Task.FromResult(Respond(request));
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
    }
}

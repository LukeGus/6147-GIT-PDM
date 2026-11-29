using System;
using System.Net;
using System.Net.Http;
using Frc6147.Pdm.Core.Auth;
using Frc6147.Pdm.Core.Git;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.Core
{
    // Everything one person needs on this PC: settings, sign in, portal, Git and the vault (once set up).
    public sealed class PdmSession : IDisposable
    {
        public PdmSettings Settings { get; }
        public string Profile { get; }
        public string DataDir { get; }
        public AuthService Auth { get; }
        public PortalClient Portal { get; }
        public GitRunner Git { get; }
        public HttpClient Http { get; }
        public HttpClient LongHttp { get; }
        public string ClientName { get; }

        // SOLIDWORKS has no .NET config, so code in its process gets the old TLS 1.0 default. The server needs TLS 1.2 or newer.
        static PdmSession() => ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

        public PdmSession(PdmSettings settings, string profile, string clientKind, ITokenStore store = null, HttpMessageHandler handler = null)
        {
            Settings = settings;
            Profile = string.IsNullOrEmpty(profile) ? "default" : profile;
            DataDir = PdmPaths.DataDir(Profile);
            Http = handler == null ? new HttpClient() : new HttpClient(handler);
            Http.Timeout = TimeSpan.FromSeconds(60);
            LongHttp = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            ClientName = PortalClient.ClientName(clientKind);
            Auth = new AuthService(settings, store ?? new WindowsTokenStore(Profile, settings.GiteaHost), Http);
            Portal = new PortalClient(settings, Auth, Http, ClientName, handler == null ? LongHttp : Http);
            Git = new GitRunner(DataDir);
        }

        public ProfileState State => ProfileState.Load(DataDir);

        // The vault for this profile, set up or not. Path comes from the profile, else the default choice.
        public Vault.Vault OpenVault(ICadHost host, string pathOverride = null)
        {
            var path = pathOverride ?? State.VaultPath ?? VaultSetup.ChoosePath(Settings).Path;
            return new Vault.Vault(Settings, path, DataDir, Profile, Git, Auth, Portal, host);
        }

        public void Dispose()
        {
            Http.Dispose();
            LongHttp.Dispose();
        }
    }
}

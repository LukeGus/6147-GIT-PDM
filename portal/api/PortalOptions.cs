namespace Pdm.Portal;

// Settings come from environment variables like Pdm__GiteaLocalUrl (see deploy/portal.env.template).
public sealed class PortalOptions
{
    public const string Section = "Pdm";

    public string Db { get; set; } = "";
    public string PortalUrl { get; set; } = "";
    public string GiteaPublicUrl { get; set; } = "";
    public string GiteaLocalUrl { get; set; } = "";
    public string Org { get; set; } = "";
    public string VaultRepo { get; set; } = "vault";
    public string Branch { get; set; } = "main";
    // More repos to index besides the vault, separated by commas (the portal test repo).
    public string ExtraRepos { get; set; } = "";
    public string TeamName { get; set; } = "Team";
    public string AdminsTeamName { get; set; } = "Admins";
    public string ServiceUser { get; set; } = "";
    public string ServiceToken { get; set; } = "";
    public string OAuthClientId { get; set; } = "";
    public string OAuthClientSecret { get; set; } = "";
    public string AddinClientId { get; set; } = "";
    public string AddinRedirect { get; set; } = "http://127.0.0.1/callback";
    public string WebhookSecret { get; set; } = "";
    public string HookSecret { get; set; } = "";
    public string DataDir { get; set; } = "";
    public int LockPollSeconds { get; set; } = 30;
    public int IndexSafetySeconds { get; set; } = 300;
    public int MaxPreviewMb { get; set; } = 50;
    public int MaxShopFileMb { get; set; } = 200;
    public bool BackgroundJobs { get; set; } = true;
    public string GitPath { get; set; } = "git";
    // Gitea accounts that start with this are setup and test accounts, not people.
    public string SystemUserPrefix { get; set; } = "pdm-";
    // Email domain for accounts made in the portal. Nobody gets mail, Gitea just needs an address.
    public string UserEmailDomain { get; set; } = "pdm.invalid";

    public IEnumerable<string> Repos =>
        new[] { VaultRepo }.Concat(ExtraRepos.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    public bool IsWatched(string repo) => Repos.Contains(repo, StringComparer.OrdinalIgnoreCase);

    public string CanonicalRepo(string? repo) =>
        string.IsNullOrWhiteSpace(repo) ? VaultRepo : Repos.FirstOrDefault(r => r.Equals(repo, StringComparison.OrdinalIgnoreCase)) ?? repo;

    public long MaxPreviewBytes => MaxPreviewMb * 1024L * 1024L;
    public long MaxShopFileBytes => MaxShopFileMb * 1024L * 1024L;
}

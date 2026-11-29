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
    public string ArchiveDir { get; set; } = "Archive";
    // More repos to index besides the vault, separated by commas (the portal test repo).
    public string ExtraRepos { get; set; } = "";
    public string TeamName { get; set; } = "Team";
    public string AdminsTeamName { get; set; } = "Admins";
    public string ServiceUser { get; set; } = "";
    public string ServiceToken { get; set; } = "";
    public string OAuthClientId { get; set; } = "";
    public string OAuthClientSecret { get; set; } = "";
    public string AddinClientId { get; set; } = "";
    public string AddinMinVersion { get; set; } = "0.0.0";
    public string AddinMaintenanceUser { get; set; } = "";
    public string AddinDownloadUrl { get; set; } = "";

    public static bool TryAddinVersion(string? value, out Version? version)
    {
        return Version.TryParse(value, out version) && version.Build >= 0 &&
            version.Revision < 0 && version.ToString(3) == value;
    }

    public string? CheckAddinVersion(string? value)
    {
        var minimum = Version.Parse(AddinMinVersion);
        if (minimum == new Version(0, 0, 0) ||
            (TryAddinVersion(value, out var version) && version >= minimum)) return null;
        return $"Update 6147 PDM to version {minimum} or newer before checking in.";
    }
    public string AddinRedirect { get; set; } = "http://127.0.0.1/callback";
    public string WebhookSecret { get; set; } = "";
    public string HookSecret { get; set; } = "";
    public string DataDir { get; set; } = "";
    public int LockPollSeconds { get; set; } = 30;
    public int IndexSafetySeconds { get; set; } = 300;
    public int MaxPreviewMb { get; set; } = 50;
    public int MaxShopFileMb { get; set; } = 200;
    // Biggest website check in, all files together.
    public int MaxCheckInMb { get; set; } = 300;
    // Push option value for website check ins (pdm-client=web).
    public string WebClient { get; set; } = "web";
    // Where the add-in keeps the vault on a PC (VAULT_PATH), sent with / so it survives the env file.
    public string VaultPath { get; set; } = "";
    // Folder with the approved SOLIDWORKS templates (ADDIN_TEMPLATES_DIR).
    public string TemplatesDir { get; set; } = "00 Templates";
    public string VaultPathForPc => VaultPath.Replace('/', '\\');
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
    public long MaxCheckInBytes => MaxCheckInMb * 1024L * 1024L;
}

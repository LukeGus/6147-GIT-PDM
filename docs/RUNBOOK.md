# Runbook

Admin steps for the 6147 PDM. For daily tasks, see the [Admin Guide](guide/ADMIN-GUIDE.md).

## Config
- Every value scripts need is in `config/vultr.env`. Change it there, never in a script.
- A new key goes in both `config/vultr.env` and `config/example.env`.
- For another server, copy `config/example.env` to `config/<name>.env`, fill it in, and run scripts with `PDM_CONFIG=config/<name>.env` (bash) or `$env:PDM_CONFIG = 'config\<name>.env'` (PowerShell).

Check the config:
```
bash scripts/check-config.sh
powershell -File scripts\Test-Config.ps1
```
Both print OK or FAIL for each check and end with "All checks passed".

## Update the parts library

1. On the admin PC run `powershell -File addin/Build-Addin.ps1 -OutDir out/g11`. On a new vault publish the seed and approved templates first.
2. Review `vault-seed/library.json` against the parts the team uses. Each part has a `category`, which is its folder under `Library` (for example `Electronics/Motors` or `Hardware/Screws`). The list of categories is `LibraryIndex.Categories` in the portal and `LibraryImport.Categories` in the add-in. Keep them the same.
3. To add a vendor part with a direct HTTPS link, run `powershell -File scripts/Add-LibraryEntry.ps1 -Url <link> -Vendor <vendor> -Pn <part number> -Name <name> -Category <category> -Source <product page>`. It downloads the file, checks it is STEP, and pins the SHA256 in the catalog. Add `-ZipEntry` for a ZIP and `-SizeClass module` for big modules. Most vendor stores block scripts, so for those parts use **Add a part** on the website instead (see below). See [CAD sources](notes/library-sources.md).
4. Run `powershell -STA -File scripts/Update-Library.ps1`. It opens a separate SOLIDWORKS session, checks in and releases the parts, and saves the website picture and 3D view for each part (also for older parts that have none). The log is under `%LOCALAPPDATA%\6147 PDM\library-work`. One part can be retried by passing `-PartNumber` and its catalog number.
5. After kickoff, open the official field page and SOLIDWORKS Kit of Parts page. Add the season under `seasons` in the catalog with separate `Field` and `KoP` arrays. Use the same fields as a vendor item. For a ZIP, add `zipEntry` with the exact path to the STEP file inside it, and hash the ZIP. Use small models for items the team needs. Run the update once with `-Content Field` and once with `-Content KoP`.

Imported parts are fixed models for fit checks. The release gives the model a revision and tags it. Students pick `Library` in the vault folder list and use **Get latest** before inserting.

### Parts asked for on the website

Anyone can use **Add a part** on the Library page of the website (or in the 6147 tab). They upload the vendor STEP or ZIP, or paste a link, and fill in vendor, part number, name and category. The request waits in the portal (`/api/library/requests`, files under `PORTAL_DATA_DIR/files/library-requests`) until someone with the add-in opens **Library** in SOLIDWORKS and clicks **Make them now**. The add-in takes the request, converts the STEP, checks the new part in and tells the person who asked. A request someone took but did not finish goes back to waiting after 30 minutes. A failed request shows the reason on the website, and the person who asked or an admin can try it again or cancel it. Parts made this way stay In work until someone opens them, checks them and releases them.

Run `scripts/Test-Library.ps1 -PartNumber @('REV-21-1650', 'REV-21-3005', 'REV-21-2102')` from Windows PowerShell to check a real assembly. It checks the live library with a second account and puts the assembly in the portal test repo.

## Remove test files from the live vault

Run `scripts/Remove-TestFiles.ps1` without arguments to review its list. Run it with `-Apply -ApprovedPath` and the exact reviewed vault paths to delete those files. The script uses its own admin clone. It purges matching records from Deleted and removes pending shop records and the named TEMP folders on this PC. Git history, LFS objects, used numbers and any published release or package are kept. Keep tests in the test repos.

## G12 rehearsal

1. Run `bash scripts/g12-repo.sh setup` and `bash portal/run-deploy.sh --with-g12`. The scripts set up the private test repo and add it to the portal's test data picker.
2. Run `powershell -File scripts/release-addin.ps1 -PackageOnly -StudentOnly`, then `powershell -File scripts/Start-G12.ps1 -Prepare`. They stage the installer and launcher in `C:\Users\Public\Documents\6147 G12 Test`.
3. Close SOLIDWORKS in both Windows accounts. Run the staged installer in each account. Then run `powershell -ExecutionPolicy Bypass -File "C:\Users\Public\Documents\6147 G12 Test\Start-G12.ps1"` in each account. A uses their usual Gitea account. B uses the test student's Gitea account. In the folder picker, select the subsystem and the library. B can open a file page with **Show in the portal** in the 6147 tab. An Admin can select the G12 repo under **Storage and test data** to find its Shop and Activity pages.
4. Use the checks in [the G12 test report](test-report.md). The automated SOLIDWORKS check uses `addin\Pdm.Tests\Test-CadVault.ps1 -G12 -Stage <add-in stage> -Plate <real test part>`. Use `-Benchmark` in place of `-G12` and pass a real part between 1 and 10 MB to create and time a large assembly.
5. After the tests, close both test SOLIDWORKS windows and run the same `Start-G12.ps1` command with `-Cleanup` in each Windows account. Deploy the portal with `bash portal/run-deploy.sh`, then run `bash scripts/g12-repo.sh cleanup`. This removes the rehearsal data and keeps used numbers. Remove the reviewed shared installer folder when both accounts are done.

To check the new Shop PDF in a browser, set `PDM_E2E_G12_NUMBER` to the part number from the rehearsal. With revision B released, run `bash portal/web/e2e/run.sh --no-seed --trace off -g 'G12 Shop'` from Git Bash.

On a personal PC, an administrator can run `powershell -File scripts/Set-RehearsalWindowsUser.ps1 -Name PdmRehearsal` to make a temporary standard Windows account. Its password is stored as `G14_WINDOWS_TEST_PASSWORD`. Use the staged installer under that account. When the test session is closed, run the same command with `-Remove` to remove the account and its temporary profile.

With SOLIDWORKS closed, sign in with the normal and `second` profiles and run `powershell -File addin\Pdm.Tests\Test-CadVault.ps1 -HandsOn` to drive the handoff and offline checks in two SOLIDWORKS processes. It briefly cuts this PC off from the server and reconnects it after saving the edit. Add `-WindowsUser PdmRehearsal` to run B under the temporary Windows account. B closes its SOLIDWORKS when the test ends. Use `-UiChecks` for the drag, outside-vault and version checks.

## Secrets
- File: `C:\Users\Luke\.6147-pdm\secrets.env`, one `NAME=value` per line. Never commit, paste or log it.
- The names scripts need are in `config/secret-names.txt`. To add any that are missing (empty, existing lines untouched):
  ```
  powershell -File scripts\Initialize-Secrets.ps1
  ```
- Scripts fill in values themselves with `Set-PdmSecret`. When one does, copy the new value to your password manager.

## Materials and Shop

- Use **Materials** in the portal to add a shared material. For a printed sample, copy the model volume in cm3 from its SOLIDWORKS data card, weigh the finished print in pounds, and enter both values along with the filament and printer settings. The portal calculates the effective density. Keep separate profiles for settings that produce different densities.
- Use **Archive completed** on **Shop** to move made jobs into **Shop history**. Use **Reopen** when another run of that revision is needed. The activity log records the earlier completion.
- Admins can break a check out in the SOLIDWORKS file menu or on **Who has what**. Local edits stay on the first PC. If that user had a waiting check-in, preserve the local vault and coordinate recovery before asking them to try again.
- To clean up an older vault, run `bash vault-seed/organize-vault.sh`. It checks the old folders and removes README-only duplicates. It keeps paths to tracked CAD. Publish the matching seed and template tag using the scripts below.

## Add-in downloads and releases

The download button at the top of the portal opens the Downloads page, which links to the download page at `https://pdm.tonkabots.site/updates/`. It has a normal Let's Encrypt certificate, so no certificate setup is needed on any PC. The page shows the current version, the machine setup MSI (step 1, once per PC, admin) and the Windows MSI (step 2, each person). Close SOLIDWORKS before running it. Future add-in updates install after SOLIDWORKS closes.

1. On a new server, run the regular server and Gitea setup scripts below. They set up the firewall and Caddy, and Caddy gets the certificates. Run the portal API and web deploy scripts to add the download link.
2. Add-ins from 0.9.23 use normal Windows HTTPS trust for updates. Add-ins 0.9.22 and older pinned the old server's private certificate, so they cannot update by themselves. Install 0.9.23 by hand once on those PCs.
3. On a PC without machine registration, an admin downloads `6147-PDM-<version>-Machine.msi` from step 1 on the download page. School IT can deploy it with `msiexec /i 6147-PDM-<version>-Machine.msi /qn`. The machine key works across add-in updates. Remove the MSI only when the PC no longer needs the add-in for any user.
4. Set `ADDIN_VERSION` in both config files for a new release. Use the pinned WiX and Inno Setup compilers. WiX builds the user and machine MSIs. Inno Setup builds the compatibility installer for older auto-update clients. WiX asks the builder to review and accept its terms once with `wix eula accept wix7`. The release script prints the WiX tool path if the terms have yet to be accepted.
   ```powershell
   powershell -File scripts\release-addin.ps1
   ```
   Use `-PackageOnly` for a local build. Use `-PublishOnly -Version <version>` to retry publishing the exact saved packages in `addin/out/g9-package-<version>`. The feed accepts new versions in increasing order. Open the page and verify the version before raising the minimum.
5. Set `ADDIN_MIN_VERSION` in `config/vultr.env` to the oldest supported release and rerun `bash portal/run-deploy.sh`. Use `0.0.0` during pilots to allow older clients. With the minimum enabled, verify it using `bash server/hooks/test-addin-version.sh` and the dedicated portal test repo. Approved admin vault maintenance uses the `pdm-maintenance` push option with the configured Gitea admin account.

### GitHub builds and signing

The repo is public on GitHub (https://github.com/LukeGus/6147-GIT-PDM, MIT license). `.github/workflows/addin.yml` builds, tests and packages the add-in on every add-in change. A tag `v<ADDIN_VERSION>` (for example `v0.9.26`) also makes a GitHub release with the three installers. The tag must match `ADDIN_VERSION`.

1. Set `ADDIN_VERSION` in both config files, commit and push.
2. `git tag v<version>` and `git push origin v<version>`.
3. When signing is on, approve both signing requests in SignPath (add-in files, then installers). The job waits up to 2 hours for each.
4. Download the installers from the release and publish them to the team feed with `powershell -File scripts\release-addin.ps1 -PublishOnly -Version <version>` after copying them into `addin/out/g9-package-<version>`.

Signing turns on when the SignPath project exists. In SignPath, add the GitHub connector to the project and add two artifact configurations named `stage` and `installers`, with the XML from `.signpath/artifact-configurations/`. In GitHub (Settings, Secrets and variables, Actions), add the secret `SIGNPATH_API_TOKEN` and the variables `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG` and `SIGNPATH_POLICY_SLUG`. The rules are in `docs/CODE_SIGNING.md`. Only our own files get signed, never MinGit, Git LFS or NuGet DLLs.

Never put team names, student names or screenshots with real people in the repo. It is public.

To replace a dev install, close SOLIDWORKS and run `powershell -File addin\Install-Dev.ps1 -Uninstall` once, then use the portal installer. The existing machine key can stay. After that, remove the add-in from Windows Installed apps.

## The server
The server is a Vultr VPS running Debian 13 (`6147-pdm`). All live data (repos, LFS, databases, portal files, the add-in feed) is on the 200 GB volume at `/mnt/pdm-data`, bind mounted onto `/var/lib/gitea`, `/var/lib/postgresql`, `/var/lib/pdm-portal` and `/srv/6147-pdm`. It is backed up every night to Cloudflare R2 (see [Backups](#backups)).

All scripts run from your PC in Git Bash, read `config/vultr.env`, and are safe to run again. You need Tailscale on, because SSH only works over Tailscale (Tailscale SSH, no keys to manage).

1. Set it up (updates, time zone, admin user, data disk, firewall, fail2ban):
   ```
   bash infra/container/run-base.sh
   ```
   The first run logs in as root, later runs as `pdmadmin` with sudo. It formats `DATA_DISK` only if the disk has no file system, so a rerun never wipes data. OpenSSH stays off.
2. Check it:
   ```
   bash infra/container/check.sh
   bash infra/container/check.sh --reboot
   ```
   `--reboot` restarts the server first. Ends with "All checks passed".

Log in: `ssh pdmadmin@100.126.255.55` (Tailscale). If Tailscale is down, use the console in the Vultr dashboard. To lift a fail2ban ban: `sudo fail2ban-client set pdm-gitea unbanip <ip>` (this also removes it from Cloudflare).

Firewall: the server's own nftables table `inet pdm` lets in TCP 80 and 443 from Cloudflare's IP ranges only, UDP 41641 (direct Tailscale path) from anywhere, and everything on `tailscale0`. The Vultr firewall group can stay at TCP 80 and 443 in.

DNS: `pdm.tonkabots.site` and `git.tonkabots.site` are A records for 64.177.15.186 in Cloudflare, proxied (orange cloud). Caddy uses a 15 year Cloudflare Origin certificate (until 2041), so nothing needs renewing. See [Cloudflare](#cloudflare).

fail2ban bans an IP for 30 minutes after 10 failed Gitea sign ins in 10 minutes. A whole school shares one IP, so keep the limits generous. The ban is an IP Access Rule in Cloudflare (notes "fail2ban pdm-gitea"), because a ban on the server would block Cloudflare itself.

### Cloudflare

Both sites go through the Cloudflare proxy (free plan). Cloudflare blocks known attacks and floods before they reach the server, and the server only answers Cloudflare.
- Turn on or off: set `CLOUDFLARE_PROXY=true` or `false` in `config/vultr.env`, then `bash server/cloudflare/run-setup.sh`. It changes things in a safe order so nobody is cut off. It waits 5 minutes for DNS caches.
- Check: `bash server/cloudflare/check.sh`. It checks both sites go through Cloudflare, the server does not answer directly, Gitea logs real client IPs, and a fail2ban ban reaches Cloudflare. You do not need to run it on a schedule.
- Certificate: `bash server/cloudflare/origin-cert.sh` gets a Cloudflare Origin certificate for both names (15 years). The key is made on the server and never leaves it. It only asks for a new one if the certificate is missing, wrong or has less than a year left. `server/gitea/run-setup.sh` runs it for you. Turning the proxy off makes Caddy use Let's Encrypt again.
- Settings it sets: SSL "Full (strict)", minimum TLS 1.2, "Always Use HTTPS" off (Caddy redirects, and Let's Encrypt needs plain http). Do not turn on Bot Fight Mode. It blocks git and the add-in.
- Upload limit: Cloudflare stops any single upload over 100 MB. So the add-in refuses files over `LFS_MAX_FILE_MB` (95) with a plain message, and the website check in, shop files and field parts are limited to 95 MB.
- Real client IPs: Caddy takes the IP from `CF-Connecting-IP`, only from Cloudflare's ranges, and passes it on as `X-Forwarded-For`. Cloudflare's ranges are read fresh each time `server/gitea/run-setup.sh` or `infra/container/run-base.sh` runs.
- Tokens (user API tokens in the Cloudflare dashboard, User settings, API credentials, API tokens):
  - `CLOUDFLARE_API_TOKEN` (`6147 PDM setup`), only on the admin PC: a Zone policy for tonkabots.site with DNS Edit, Zone Settings Edit and SSL and Certificates Edit. Make it from the "Edit zone DNS" template, then edit the policy, pick the zone and add the other two.
  - `CLOUDFLARE_F2B_TOKEN` (`6147 PDM fail2ban`), on the server in `/etc/fail2ban/pdm-cloudflare.hdr`: a Zone policy for tonkabots.site with only Firewall Services Edit.

### Move to a new server

`scripts/migrate-server.sh` copies everything from an old server to a new one: the three databases (users, password hashes, tokens, OAuth apps, locks, portal data), Gitea repos and LFS, portal keys, previews and shop files, and the add-in feed. It checks every file with SHA256. It stops Gitea and the portal on the old server and leaves them stopped. Run, in order:
```bash
bash infra/container/run-base.sh
bash server/gitea/run-setup.sh
bash scripts/migrate-server.sh config/<old>.env
bash server/gitea/admin-setup.sh
bash portal/run-deploy.sh
bash portal/web/run-deploy.sh
bash scripts/test-server.sh
```
`admin-setup.sh` points the portal sign in at the new URL (Gitea gives the portal a new client secret, saved in the secrets file). Everyone signs in once more, because sign ins are tied to the server address. Clones on team PCs follow the new address by themselves with add-in 0.9.23 or newer.

### Rebuild an empty server

1. Check whether the old server or its volume can still be recovered. A fresh server from this repo gets the services, templates and starter vault. Live CAD history, user accounts, releases and shop downloads need the old data. Confirm any destructive work with the team lead first.
2. On the admin PC, open the checked-out repo and connect to Tailscale. Verify the target and paths in `config/vultr.env`. Have Git Bash, Git LFS, jq, Node.js and the pinned .NET SDK ready. See [Add-in build tools](#add-in-build-tools-windows-no-admin) for the SDK. Keep the secrets file in its configured location. If it is missing, run `powershell -File scripts/Initialize-Secrets.ps1` before setup.
3. Run these in Git Bash, in order:
   ```bash
   bash scripts/check-config.sh
   bash infra/container/run-base.sh
   bash infra/container/check.sh
   bash server/gitea/run-setup.sh
   bash server/gitea/admin-setup.sh
   bash portal/run-deploy.sh
   bash portal/web/run-deploy.sh
   bash vault-seed/push-seed.sh
   bash vault-seed/release-templates.sh
   bash scripts/test-server.sh
   ```
4. Follow [Add-in downloads and releases](#add-in-downloads-and-releases) to publish the student and machine installers. Install from that page on a pilot PC. Open SOLIDWORKS, sign in, get the vault folders and open a template.
5. Add the roster again if starting with a new database. Use [Update the parts library](#update-the-parts-library) to rebuild the catalog if needed. Copy any new admin, service or database secrets to your password manager.

## Git server (Gitea, PostgreSQL, Caddy)
All scripts run from your PC in Git Bash, read `config/vultr.env`, and are safe to run again. Run them in this order on a new server (after the server steps above).

1. Install or update PostgreSQL, Gitea and Caddy:
   ```
   bash server/gitea/run-setup.sh
   ```
   Makes any missing database passwords and Gitea keys in the secrets file, checks the Gitea download (SHA256 and GPG signature), writes the config files from the templates in `server/gitea/`, and only restarts what changed.
2. Accounts, org, teams, the vault repo, branch protection, tokens and the server hook:
   ```
   bash server/gitea/admin-setup.sh
   ```
   Saves `GITEA_ADMIN_PASSWORD`, `GITEA_ADMIN_TOKEN`, `GITEA_BOT_TOKEN` and the test user passwords in the secrets file. Copy new values to your password manager.
3. Check everything (takes about 4 minutes, uploads a 50 MB test file):
   ```
   bash scripts/test-server.sh
   ```
   Ends with "All checks passed".

Log in to Gitea: https://git.tonkabots.site/ as `pdm-admin` with `GITEA_ADMIN_PASSWORD`.

Never edit `/etc/gitea/app.ini`, the Caddyfile or `pdm.conf` on the server. Change the template in `server/gitea/` (or a value in config), then run step 1 again.

### The server hook
- Install or update it in a repo: `bash server/hooks/install-hook.sh vault`. `admin-setup.sh` does this for the vault.
- Gitea's admin task "Resynchronize git hooks" can remove it. Run the line above again after using that task.
- Lock test only: `bash server/hooks/test-locks.sh --hook` (with the hook) or `--no-hook` (without). It remakes the `pdm-lock-test` repo and never touches the vault.
- Changes in `Archive/` are refused for everyone. To change Archive on purpose, push as `pdm-admin` with `git push -o pdm-archive`.
- Break someone's lock: use the portal (see Portal API below). By hand: in Gitea open the repo, Settings, LFS, Locks, and remove it, or as an admin `git lfs unlock --force --id <lock id>`. Ask the person first if you can.

### Test accounts
`pdm-test-a`, `pdm-test-b` and `pdm-e2e` are blocked except while a test runs. Every test script turns them on at the start and blocks them again at the end, also when the test fails or you press Ctrl+C. `pdm-e2e` is in Team, so it can read the real vault when it is on.
- `bash scripts/test-accounts.sh status` shows each one.
- `bash scripts/test-accounts.sh on` and `off` do it by hand, for example around `addin/login-second-user.sh` and the G12 steps below. Always run `off` when you are done.
- `off` deletes their tokens and website or add-in sign ins first, because Gitea still takes an old token for git even when the account is blocked. Then it blocks sign in.
- Do not run two test scripts at the same time. The first one to finish blocks the accounts for the other.
- `admin-setup.sh` blocks them when it ends.

### Passwords and tokens
- New admin password: put the new value on the `GITEA_ADMIN_PASSWORD` line in the secrets file, then run `admin-setup.sh`.
- New admin token: run `bash server/gitea/admin-setup.sh --rotate-admin-token`. It proves the replacement during setup before deleting the old setup tokens. The new token can manage accounts, teams, and repos and read the signed-in user. Copy the new `GITEA_ADMIN_TOKEN` to your password manager.
- New bot token: empty `GITEA_BOT_TOKEN` and run `bash server/gitea/admin-setup.sh`. The hook token can read repos. The script installs the new value in the hook settings.
- Database passwords: change `GITEA_DB_PASSWORD` or `PORTAL_DB_PASSWORD`, then run `run-setup.sh` (it updates PostgreSQL and app.ini together).
- Never change `GITEA_SECRET_KEY` once Gitea has data. Gitea uses it to encrypt things like 2FA secrets.

### Upgrades
- Gitea: read the release notes and [upgrade guide](https://docs.gitea.com/installation/upgrade-from-gitea/). Pick an exact version and set `GITEA_VERSION` and `GITEA_SHA256` (from `https://dl.gitea.com/gitea/<version>/gitea-<version>-linux-amd64.xz.sha256`) in both config files. Check the signature key pin against the release. Run `bash server/gitea/run-setup.sh`, then `bash scripts/test-server.sh`. Confirm sign-in, Git LFS and the portal checks pass. Gitea can migrate its database on first start. Only use the old binary if the release notes or a checked migration status confirm the old version can read that database.
- Caddy: set `CADDY_VERSION`, run `run-setup.sh`. It is held so automatic updates never change it.
- PostgreSQL: gets Debian security updates by itself. A new major version is a bigger job; ask first.

### The vault seed
The vault starts with `.gitattributes`, `.gitignore`, `.pdm/` and the folder layout from `vault-seed/content`. Format: `docs/vault-format.md`.

1. Check the seed on your PC (no server needed, about 30 seconds):
   ```
   bash vault-seed/test-seed.sh
   ```
2. Push it (only adds files the vault does not have, never changes or deletes one):
   ```
   bash vault-seed/push-seed.sh
   ```
   It lists files that are already there and differ from the seed, and leaves them alone. Run it on a new server after `admin-setup.sh`.
3. Round trip test (remakes `pdm-seed-test`, then only reads the vault). `test-server.sh` runs it too:
   ```
   bash vault-seed/test-vault.sh
   ```

To push a changed seed file on purpose: `bash vault-seed/push-seed.sh --replace "README.txt"` (only the files you name). To remove an empty folder: delete it from `vault-seed/content`, then `bash vault-seed/remove-folders.sh "2027/Offseason"` (stops if the folder holds anything but README.txt files).

To change settings or `.gitattributes` once the vault is in use, change the file in the vault with a normal check in, and change `vault-seed/content` the same way so a rebuild matches.

### Team templates

1. In the 6147 tab, choose **Get latest**. Then use **New file**. This also works if you download only your subsystem.
2. For a drawing, pick its model. The sheet uses letter paper, landscape. The title block uses the model's number, name, material, designer and revision. The date comes from the drawing and the scale comes from the sheet.
3. For a BOM, open an assembly drawing and choose **Insert > Tables > Bill of Materials**. Choose `6147 BOM.sldbomtbt` from `00 Templates`.

The set also has `6147 New Part.sldprt.blank` and `6147 New Assembly.sldasm.blank`: empty files made from the templates. The website's New file hands them out under the new number and name. They are plain files in the vault, not CAD files, so they do not show up as parts.

To build a fresh set, first build the add-in. Run `scripts/Build-CadTemplates.ps1 -OutputDirectory <empty folder>` in Windows PowerShell on a PC with SOLIDWORKS. The script uses a separate SOLIDWORKS session. Check the title block and BOM in a sample drawing before copying the six files to `vault-seed/templates`. The seed copies them to `00 Templates` in the vault, where Git LFS stores and locks them.

To publish on a new vault, run `bash vault-seed/push-seed.sh` and then `bash vault-seed/release-templates.sh`. The second script checks the six LFS files against the seed and tags the approved set. Keep the old tag when publishing a new revision. Change `ADDIN_TEMPLATES_RELEASE` in both config files for the new tag and publish an add-in build that uses it. Check out existing template files before editing them.

The material database uses the SOLIDWORKS 2026 entries for 6061-T6 (SS), 7075-T6 plate (SS), PC High Viscosity, PE High Density, and Nylon 101. PLA and PETG use typical solid filament densities for mass estimates. [PLA data sheet](https://prusament.com/wp-content/uploads/2022/10/PLA_Prusament_TDS_2021_10_EN.pdf), [PETG data sheet](https://prusament.com/wp-content/uploads/2022/10/PETG_Prusament_TDS_2021_10_EN.pdf).

### Logs
- `journalctl -u gitea`, `journalctl -u caddy`, `journalctl -u postgresql@17-main`, `journalctl -u pdm-portal` (on the server, with sudo).

## Portal API
All scripts run from your PC in Git Bash and are safe to run again. On a new server the order is: `run-setup.sh`, `admin-setup.sh`, `run-deploy.sh`, then `push-seed.sh`. The server hook asks the portal about files being revised, so check-ins stop until the portal is up.

1. Gitea side (service account `pdm-portal`, its token, the OAuth2 apps "6147 Portal" and "6147 PDM add-in", the push webhooks, the hook settings). `admin-setup.sh` runs it too:
   ```
   bash portal/api/gitea-setup.sh
   ```
   Saves `PORTAL_GITEA_TOKEN`, `PORTAL_OAUTH_CLIENT_SECRET`, `WEBHOOK_SECRET` and `HOOK_SHARED_SECRET`. Copy new values to your password manager. It only changes an OAuth app (and its secret) if the app's settings differ or the secret is missing from the secrets file; then run step 2 again.
2. Build and install (needs the .NET SDK from `scripts\Install-DotnetSdk.ps1`):
   ```
   bash portal/run-deploy.sh
   ```
   Publishes a self-contained Linux build, sends it to `/opt/pdm-portal/releases/<time>-<commit>`, writes `/etc/pdm-portal/portal.env` and `pdm-portal.service`, updates the database and switches `current`. On startup the service waits for Gitea to answer before indexing. The script waits for the portal health check and keeps the newest 3 releases. To go back, point `/opt/pdm-portal/current` at an older release and run `systemctl restart pdm-portal`. Check migration compatibility first.
3. Run `bash scripts/test-server.sh`. It checks private access and hook settings, signs in like the browser and the add-in, and does a live check-in on `pdm-portal-test`. The API spec requires a team sign-in. Caddy keeps the signed Gitea webhook and the release check on loopback.

Data lives in `/var/lib/pdm-portal` (mirror repos, previews, shop files, sign in keys) and the `portal` database.

### Tests
```
bash portal/api.Tests/run-tests.sh          allow at least 10 minutes
bash portal/api.Tests/run-tests.sh --unit   unit tests only, no server needed
```
The integration tests remake `frc6147/pdm-portal-test`, set up `PortalTestTeam` and `PortalTestAdmins`, replace the test users' `read:user` tokens, and reach the separate `portal_test` database through SSH. Keep this suite separate from other tests that use the same test repo or database.

### Rebuild and secret history checks

- Download `GITLEAKS_VERSION` from the official release and check its archive checksum. Fetch the project refs, stage changes, then run `bash scripts/test-secret-history.sh <path to gitleaks>`. It scans project history, staged changes and a read-only mirror of the vault, with full redaction.

### Everyday admin
- Break a check out: web app, Who has what, Break check out (admins only). The dialog names the file and the person and asks why. It is written to the activity feed. The API is `POST /api/locks/{id}/break`.
- The index looks wrong, or after restoring the database: `bash portal/reindex.sh`. It stops the portal, reads every commit again, and starts it. Releases, part numbers, uploads and activity stay. A file that was in "being revised" with no check in since comes back as Revising only if its release row has the revise recorded (it always does for revises made through the API).
- Run the indexer now: `POST /api/index/run?repo=vault` as an admin. Normally the webhook does it within a second, with a full check every 5 minutes.
- Unused part numbers go back after `reserveDays` (in `.pdm/settings.json`, now 7), checked every hour.
- Upload limits: `PORTAL_MAX_PREVIEW_MB`, `PORTAL_MAX_SHOP_FILE_MB` and `PORTAL_MAX_CHECKIN_MB` in config, then `run-setup.sh` (Caddy uses the check in limit for `/api`) and `run-deploy.sh`. Keep the check in limit at least the shop limit.
- The live check in `test-server.sh` leaves releases for `pdm-portal-test` in the portal database. They are harmless. `portal/web/e2e/seed.sh` clears them.

### Data card fields (Name, no Vendor)
- The card is Number, Name, Material, Designer, Subsystem, Process, Revision and State. `bash vault-seed/migrate-card-fields.sh [repo]` moves a vault to it: it takes the property list, file name rule and Process list from the seed, keeps the vault's season and subsystems, replaces the settings schema, and renames Description to Name on every meta file. Safe to run again.
- Processes: Admin, Season and subsystems, Processes. Saving checks in `.pdm/settings.json`.

### Working from the website
- The portal checks out and checks in as the signed in person, with their own Gitea token. Web sign in asks for `read:user write:repository`, the same as the add-in. The tokens are kept encrypted in the `user_tokens` table with the portal's Data Protection keys (`PORTAL_DATA_DIR/keys`). Signing out removes them.
- After the first deploy with this, everyone sees "Sign in once more to work from the website" until they sign in again, and Gitea shows the Allow page once.
- Website check ins are built in `PORTAL_DATA_DIR/web/<repo>.git` and pushed with `-o pdm-client=web` (`PORTAL_WEB_CLIENT`), so the server hook checks them like any other push. Their commit message ends with `Pdm-Source: web`. Uploads wait in `PORTAL_DATA_DIR/staging` and are removed after a day.
- A refused website check in shows the hook's message to the student. To see why a push failed: `journalctl -u pdm-portal | grep "Web check in"`.
- If `PORTAL_DATA_DIR/web` gets into a bad state, stop the portal, delete that folder, and start it. It is made again on the next check in.
- When the add-in checks out a file whose data card was last changed on the website, it copies the file level card values into the SOLIDWORKS file, so they stay at the next check in.

### Secrets
- New portal token: empty `PORTAL_GITEA_TOKEN`, run `gitea-setup.sh`, then `run-deploy.sh`.
- New webhook or hook secret: empty `WEBHOOK_SECRET` or `HOOK_SHARED_SECRET`, run `gitea-setup.sh`, then `run-deploy.sh`.
- New OAuth secret: empty `PORTAL_OAUTH_CLIENT_SECRET`, run `gitea-setup.sh`, then `run-deploy.sh`. Everyone signed in to the web app stays signed in.

## Portal web app
Needs Node.js 24 (`NODE_MAJOR`) on your PC. Look and words follow `docs/UI.md`.

1. First time on a server: `bash server/gitea/run-setup.sh` makes `PORTAL_WEB_DIR` and points Caddy at it. `bash server/gitea/admin-setup.sh` makes the test account `pdm-e2e` (secret `PORTAL_E2E_PASSWORD`).
2. Deploy:
   ```
   bash portal/web/run-deploy.sh
   ```
   Runs `npm ci`, the type check and unit tests, builds, sends it to `PORTAL_WEB_DIR/releases/<time>-<commit>` and switches `current` in one step. Keeps the newest 5. To go back, point `current` at an older release (no restart needed).
3. Check: `bash scripts/test-server.sh` (web app, deep links, cache headers) and the browser tests below.

### Browser tests
```
bash portal/web/e2e/run.sh              seed the test repo, run all Playwright tests, save screenshots
bash portal/web/e2e/run.sh --no-seed    skip the seed
```
The seed (`portal/web/e2e/seed.sh`) remakes `frc6147/pdm-portal-test` with sample parts and clears what the portal knows about that repo. It never touches the vault. Tests sign in through the real Gitea page as `pdm-e2e` (a Team member) and `pdm-admin`. Screenshots go to `docs/screenshots/g6`. One test gets a real part number (it goes back after 7 days if unused).

### People (Admin page)
- Add one person in **Admin > People > Add a person**. Enter their display name and a lower case user name. Tick **Admin** only for members of Admins. Everyone gets Team access.
- For a roster, run `bash scripts/add-member.sh <user-name> "<display name>" Team` from Git Bash for each person after Gitea setup. Use `Admins` for an approved admin. The script saves the password under `MEMBER_TEMP_<USER_NAME>` in the local secrets file. Dashes in the user name become underscores in the key. While that key is present, repeating the same command can finish adding team access and keeps the account's password. Use the portal for other existing accounts. If a stopped script leaves a `secrets.env.add-member` directory, confirm no roster script is running and remove that empty directory before retrying.
- Choose **Reset password** if a member forgets theirs. The portal shows each new temporary password once. Give it only to that person. Ask them to sign in through the browser and choose their own password before using the add-in. Remove any saved temporary password entry after handoff and a confirmed password change. Keep the server admin, service and database passwords strong.
- When someone leaves, ask them to check in, look for any remaining locks in **Who has what**, then choose **Turn off** in **People**. The account history and files stay. Use **Turn on** to restore access.
- Accounts that start with `pdm-` (`PORTAL_SYSTEM_USER_PREFIX`) are setup and test accounts. The Admin page lists them apart and will not change them.

### Restore CAD files

On the website: **Deleted**, then **Restore** next to the file (it brings back the files deleted with it). For a file still in the vault, check it out, open **History** and choose **Make this the newest**.

In SOLIDWORKS:

1. Get latest in SOLIDWORKS. To bring back a deleted file, choose **Deleted files** at the bottom of the 6147 tab and select **Restore**. To restore a folder deletion, choose **All CAD files from the same deletion**.
2. For a file still in the vault, select its version in **History**. Use **Open read-only** to check it. Then use **Roll back as a new version**. For a released file, release the corrected version after the check-in. It replaces the old revision in Done.
3. Confirm the restore was sent and open any assembly or drawing that uses the file. For release mistakes, confirm the revision and shop downloads too.

### Season and subsystems (Admin page)
- Admin, Season and subsystems. Add, rename or remove a subsystem, or change the season. The save button says what will change.
- Saving checks in `.pdm/settings.json` to the vault with your name, plus a `README.txt` for each new folder (`<season>/Robot/<code> <name>`). Everyone gets it with Get latest.
- A subsystem that has part numbers or files cannot be removed.
- Changing the season moves the subsystem folders in the settings to the new year and makes the new year's Field and Offseason folders. Old season folders stay. Part numbers use the new year from then on.
- After the season change, keep the seed in step. Set `SEASON` in both config files. Update the subsystem defaults in `vault-seed/content/.pdm/settings.json`, keep `@SEASON@` in season paths, and add matching seed folder placeholders. Run `bash vault-seed/test-seed.sh`. Use Get latest on a pilot PC and check the new folder list and year shown when asking for a number.
- Add the new season's Field and KoP files when they are ready. See [Update the parts library](#update-the-parts-library).

### Test data in the browser
Admin, Storage and test data, Show data from: pick `pdm-portal-test` to see the sample parts. It is saved in that browser only, and a yellow note shows on every page while it is on. Pick the vault to go back.

## Add-in build tools (Windows, no admin)
Install the pinned .NET SDK for your user (safe to run again):
```
powershell -File scripts\Install-DotnetSdk.ps1
```
It goes to `%LOCALAPPDATA%\Microsoft\dotnet` and is not put on PATH (the machine dotnet would win). Build scripts call it by full path.
Config keys: `DOTNET_SDK_VERSION`, `SW_INSTALL_DIR` (the CAD test scripts use the interop DLLs in its `api\redist`), `ADDIN_INSTALL_DIR`.
The add-in itself builds without SOLIDWORKS. It uses the SolidWorks.Interop NuGet packages 32.1.0 (the 2024 API, signed by Dassault) and embeds the types it uses, so no Dassault DLLs ship. Calls added after 2024 (`IsActiveTab`, `GetTaskpaneViewWndx64`) are late bound. CI installs Inno Setup with `scripts\Install-InnoSetup.ps1` (`ADDIN_INNO_VERSION`, `ADDIN_INNO_SHA256`).

## Add-in registration on a PC
SOLIDWORKS only loads add-ins listed in `HKLM\SOFTWARE\SolidWorks\Addins`. That one key needs admin, once per PC. Everything else is per user. Details: `docs/notes/spike-results.md`.

The G1 spike (`addin/Spike/README.md`) is not installed now. If you reinstall it, close SOLIDWORKS, then:
- After a rebuild, copy new files (no admin): `powershell -File addin\Spike\Register-Spike.ps1 -CopyOnly`
- Remove it (PowerShell as administrator, so the HKLM key goes too): `powershell -ExecutionPolicy Bypass -File "<repo>\addin\Spike\Register-Spike.ps1" -Unregister`

## The 6147 PDM add-in (G7)
Code in `addin/` (see `addin/README.md`). Use these steps for a development build. For a normal install, use the portal download page.
Run the commands below from the repo folder (`cd "<repo>"` first), or give the full path to the script.

### Build
```
powershell -File addin\Build-Addin.ps1
```
Downloads MinGit and git-lfs once (`addin\tools\Get-Tools.ps1`, SHA256 checked against `MINGIT_SHA256` and `GIT_LFS_SHA256`), builds everything, and stages a ready copy in `addin\out`: the add-in, `pdm.exe`, `tools\mingit`, `tools\git-lfs` and `pdm.settings.json` (written from config: server URLs, vault repo, vault path, LFS and log settings). `-NoAddin` builds without SOLIDWORKS (pdm.exe and tests only).

To change the bundled Git or git-lfs: look up the new release and its SHA256 on the official release page (Git for Windows release notes, git-lfs `sha256sums.asc`), change both keys in `config/vultr.env` and `config/example.env`, build, run the tests.

### Install on a PC (dev install)
1. Close SOLIDWORKS.
2. `powershell -File addin\Install-Dev.ps1` (no admin): copies `addin\out` to `%LOCALAPPDATA%\6147 PDM\app`, registers the COM class for this user, turns on load at startup.
3. Once per PC, PowerShell "Run as administrator": `powershell -ExecutionPolicy Bypass -File "<repo>\addin\Register-Machine.ps1"` (the one HKLM key, no path in it, never changes).
4. Start SOLIDWORKS. The 6147 PDM tab (team logo) is in the task pane.

Remove: `Install-Dev.ps1 -Uninstall`, then `Register-Machine.ps1 -Remove` as admin.

### Where things are on a PC
| What | Where |
|---|---|
| Add-in and pdm.exe | `%LOCALAPPDATA%\6147 PDM\app` |
| Logs (no tokens) | `%LOCALAPPDATA%\6147 PDM\logs` (`ADDIN_LOG_DIR`, kept `ADDIN_LOG_KEEP_DAYS`). `addin-start.log` shows each SOLIDWORKS start and any start failure |
| Sign in | Windows Credential Manager, generic credentials `6147 PDM:<profile>@<gitea host>` (and `:refresh`) |
| Picked folders, last prune | `%LOCALAPPDATA%\6147 PDM\data\<profile>\profile.json` |
| Previews waiting to upload | `%LOCALAPPDATA%\6147 PDM\data\<profile>\previews` |
| Vault | `C:\6147 Vault`, or `%USERPROFILE%\6147 Vault` when C:\ is not writable |
| Check ins waiting while offline | `<vault>\.git\pdm-queue.json` |

The add-in's Git never reads the PC's own Git setup: `GIT_CONFIG_NOSYSTEM=1` and its own global config in the data folder. The clone's `credential.helper` is `pdm.exe --profile <name> credential`; the add-in puts it right again if the add-in moved.

### Sign in
Gitea OAuth2, public client "6147 PDM add-in", loopback redirect on a free port, PKCE. The access token lasts 1 hour and is renewed by itself; the refresh token lasts 730 hours (Gitea default) and is renewed with each use, so people sign in again only after about a month of not using it, after Sign out, or when an admin turns their account off.

### pdm.exe
Same features from a terminal: `pdm help`. Commands: login, logout, whoami, setup, folders, status, get, checkout, checkin, undo, send, number, locks, prune, credential. `--profile <name>` and `--vault <path>` let a second person work on the same PC.

Second test person (G12): run `bash scripts/test-accounts.sh on` first and `off` when you are done. `bash addin/login-second-user.sh` signs pdm.exe in as `ADDIN_SECOND_USER` (password secret `PORTAL_E2E_PASSWORD`, token never shown), then:
```
addin\out\pdm.exe --profile second --vault "%USERPROFILE%\6147 Vault Second" setup
addin\out\pdm.exe --profile second checkout "2027/Robot/Drivetrain/<file>"
addin\out\pdm.exe --profile second checkin -m "comment" "2027/Robot/Drivetrain/<file>"
```
The second clone's credential helper points at the pdm.exe that set it up. Don't rebuild `addin\out` while it is pushing.

### Tests
```
bash addin/Pdm.Tests/run-tests.sh          # unit and integration, about 6 minutes
bash addin/Pdm.Tests/run-tests.sh --unit   # unit only, no server
```
Integration tests make `frc6147/pdm-addin-test` (`ADDIN_TEST_REPO`) again each run, seed it like the vault, install the server hook, give `pdm-bot` read access (the hook reads locks with it), and use `pdm-test-a` and `pdm-test-b` with fresh tokens. They never touch the vault. `PDM_TEST_KEEP=1` keeps the work folder (logs, clones) after a run.

### When something goes wrong
- No 6147 tab: Tools, Add-Ins must list 6147 PDM. If it is listed but not active, read `addin-start.log`. If it is not listed, the HKLM key is missing (step 3 above).
- "Could not reach the server": no internet on the PC or the server is down. Check ins wait in the queue and go by themselves when the server is back (or `pdm send`).
- A check in was stopped: the message comes from the server hook, in plain words. The add-in takes the version back off so the files are just changed again; fix what it says and check in again.
- Icons look old after a rebuild with the same version: `Install-Dev.ps1` clears `%LOCALAPPDATA%\6147 PDM\icons`.

## G8 add-in checks

Build with `addin\Build-Addin.ps1`, close SOLIDWORKS, then run `addin\Install-Dev.ps1`. The G7 machine registration also works for G8. Follow [the G8 test](g8-test.md) in the 6147 tab.

If a shop upload stops after check in, reconnect and choose **Release** again on that file. The add-in reads the pending package from the account's local data folder and uses the saved commit. Keep that folder until the upload finishes. Confirm the revision and downloads on the portal.

### Backups

Every night at 03:30 the server backs up to the Cloudflare R2 bucket `6147-pdm-backup` with restic. On the 2nd of each month it tests a full restore. Backups are encrypted with `RESTIC_PASSWORD`. Keep that in your password manager. Without it nobody can open the backups.

Set up (safe to run again):
```bash
npx wrangler@4.169.1 login          # once, opens the browser
bash server/backup/run-bucket.sh    # bucket and lock rules
bash server/backup/run-setup.sh     # restic, settings and timers on the server
```
`run-setup.sh` needs `R2_ACCOUNT_ID`, `R2_ACCESS_KEY_ID` and `R2_SECRET_ACCESS_KEY` in the secrets file. Make the key in the Cloudflare dashboard: R2, Manage API tokens, Create Account API token, Object Read & Write, only the backup bucket. Save each value in a normal PowerShell window with `Set-PdmSecret R2_ACCESS_KEY_ID (Read-Host "value")`. `Read-Host` does not work through Claude's `!`.

Check:
```bash
bash server/backup/check.sh            # timers on, last backup under 26 hours old
bash server/backup/check.sh --restore  # also the full restore test and the lock test, now
```

On the server (`ssh pdmadmin@100.126.255.55`):
- `sudo pdm-backup status` lists the last backups.
- `sudo pdm-backup run` backs up now.
- `sudo journalctl -u pdm-backup -n 50` shows the last run.
- `sudo pdm-backup restic <command>` runs any restic command with the right settings. For example `sudo pdm-backup restic snapshots`, or `sudo pdm-backup restic restore latest --target /tmp/r --include /var/lib/gitea/lfs`.

Backup files cannot be deleted for 30 days (R2 bucket lock), even with the server's key. To get one file back, restore it to a folder with `--target` and copy it over. For CAD files, use History in the add-in first.

### Alerts by email

Healthchecks.io (free plan) emails the address on its account when something breaks. Nothing is sent while all is well. Three checks, all tagged `6147-pdm`:

| Check | Reports | Email when |
|---|---|---|
| 6147 PDM server | every 5 minutes (`pdm-health.timer`) | a service is down, a disk is over 90% full, the website or Gitea does not answer through Cloudflare, or a certificate has under 14 days left. Two failed runs in a row are needed, so one blip does not send an email. Also when no report comes for 15 minutes (server down). |
| 6147 PDM nightly backup | each night's backup | the backup fails, or no backup finished 3 hours after 03:30 |
| 6147 PDM monthly restore test | the restore and lock tests | a test fails, or none ran 8 hours after the 2nd at 05:00 |

The email says what failed. You get one email when a check goes down, not one every 5 minutes.

Set up (safe to run again):
```bash
bash server/monitor/run-setup.sh   # makes or updates the checks, installs pdm-health on the server
bash server/backup/run-setup.sh    # the backup reports its runs (only needed once after an update)
```
It needs `HEALTHCHECKS_API_KEY`: on healthchecks.io open the project's Settings, API Access, Create next to "API key" (not read-only). Save it in a normal PowerShell window with `Set-PdmSecret HEALTHCHECKS_API_KEY (Read-Host "value")`. Limits and times are the `MONITOR_*` keys in config.

To change who gets the email: on healthchecks.io, Integrations, add an Email integration for the new address and turn it on for the three checks. Keep the Account's Email Reports off so only failures send mail.

Check:
```bash
bash server/monitor/check.sh               # timer on, server healthy, all three checks up
bash server/monitor/check.sh --test-email  # also sends one test failure email
```

On the server: `sudo pdm-health show` runs every check and prints the result without reporting. `sudo journalctl -u pdm-health -n 20` shows the last runs.

#### Restore everything onto a new server

Not rehearsed yet. Read it through before you start.
1. Build the server: `bash infra/container/run-base.sh`, `bash server/gitea/run-setup.sh`, `bash portal/run-deploy.sh`, `bash portal/web/run-deploy.sh`, then `bash server/backup/run-setup.sh`. It finds the existing backup and does not make a new one. Run `bash server/monitor/run-setup.sh` last.
2. On the server, stop everything that writes: `sudo systemctl stop pdm-backup.timer gitea pdm-portal`.
3. Put the files back: `sudo pdm-backup restic restore latest --target /`.
4. User ids can differ on a new server, so fix owners: `sudo chown -R git:git /var/lib/gitea` and `sudo chown -R pdm-portal:pdm-portal /var/lib/pdm-portal`.
5. Put the databases back: `sudo -u postgres pg_restore --clean --if-exists -d gitea /mnt/pdm-data/backup/gitea.dump`, then the same for `portal`.
6. Start again: `sudo systemctl start gitea pdm-portal pdm-backup.timer`. Then run `bash server/gitea/admin-setup.sh` and `bash scripts/test-server.sh`.

If the add-in says the package does not match the file on the server, check History and the portal's Releases tab before changing anything. The pending record is in `%LOCALAPPDATA%\6147 PDM\data\default\shop\<file id>.json`. It records the commit and package folder. If the check-in was rejected and no release exists for that commit, rename the pending record to keep it for inspection. Correct the file, check in and choose Release again. If the portal has already tagged the version, keep its pending record and finish uploading that package.

## Second admin

So the PDM keeps running if Luke is away or graduates. Do this once with the mentor admin.
1. Give them a Gitea account in the Admins team (portal Admin page).
2. Share the secrets: put every value from `C:\Users\Luke\.6147-pdm\secrets.env` in a shared password manager vault both of you can open. The names are in `config/secret-names.txt`. Without `RESTIC_PASSWORD` nobody can open the backups.
3. Invite them to the Tailscale network, so `ssh pdmadmin@100.126.255.55` works for them. SSH only works over Tailscale.
4. Add them to the Vultr, Cloudflare and Healthchecks.io accounts (each has team or member settings), so they can pay, change DNS and get the alert emails.
5. On their PC: clone this repo, write the secrets file from the password manager, and run `bash scripts/check-config.sh`, `bash server/monitor/check.sh` and `bash server/backup/check.sh`. All three should pass.

## Later

- Team access needs a separate rollout decision. Keep the server private and share connection steps when the team lead turns access on.
- Rehearse a full restore onto a new server.

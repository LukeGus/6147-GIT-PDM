# State

Last updated: 2026-12-03.

## Steadier vault downloads, add-in 0.9.31

- Found on the server: big files (20 to 75 MB) sent through Cloudflare were cut off partway, then git-lfs tried again. With 8 files at once on slow Wi-Fi this kept happening.
- The download counter used the file number from each git-lfs progress line. That number jumps around when files download at the same time or try again, and can go past the total (the "70 of 60" bug). It now counts files that finished, so it only goes up.
- Downloads now use 4 files at once (`LFS_CONCURRENT_TRANSFERS`) and try each file up to 20 times (`LFS_MAX_RETRIES`, `lfs.transfer.maxretries`). Both are passed on the git command line too, so old clones get them without setup again.
- Not fixed yet: one laptop showed online but setup said it could not reach the server. The server never got a git request from it, only website requests, so something on that PC or network blocks git to git.tonkabots.site. Needs that PC's add-in log.
- Checked: add-in unit 73 passed (new `LfsTallyCountsFinishedFilesOnly`), full add-in suite 88 passed against the live server.

## Browse home and folder tree, add-in 0.9.30

- Website **Browse** (`/browse`) now opens on a home page instead of a plain folder list:
  - **<season> Robot**: one tile per subsystem folder, in the order from the vault settings, with its code, file count, how many files are checked out, and who changed a file last and when. One click opens the subsystem.
  - **<season> season**: Field, KoP, Offseason and other season folders. **Other folders**: Library (opens the Library page) and the rest of the top folders, like 00 Templates.
  - The last 4 folders you opened show as links at the top. Kept in the browser only.
- A folder page has the whole vault as a folder tree on the left (open folders with the arrows, the current folder is marked). On screens under 1000 px it folds into an **All folders** button.
- **List** or **Grid** on each folder page. Grid shows previews like the Library. The choice is kept in the browser.
- Portal API: `GET /api/tree/overview` lists every vault folder with the total files, check outs and last change under it, plus the season and its Robot subsystems.
- Add-in 0.9.30: the vault tree remembers which folders were open after SOLIDWORKS restarts (`OpenFolders` in `profile.json`, per profile). A new season still opens its season and Robot folders once.
- Checked: portal full suite 140 passed (10 failed once on a test repo clone while the add-in built at the same time, then passed alone), web unit 34 passed (3 new Browse tests), add-in unit 71 passed, Playwright 27 passed and 1 skipped (the G12 test) against the live portal. Live: `/api/health` 200, `/api/tree/overview` answers (401 without sign in), 0.9.30 is on the update feed. New screenshots `docs/screenshots/g6/browse-home-dark.png` and `browse-dark.png`.

## Failure emails

- Healthchecks.io (free Hobbyist plan, 20 checks) emails Luke only when something breaks. The address is on the Healthchecks.io account, not in the repo.
- `server/monitor/`: `run-setup.sh` makes or updates three checks through the Healthchecks.io API v3 (`unique: ["slug"]`, so safe to run again) and installs `pdm-health` on the server. `check.sh` checks it all, `--test-email` sends one test failure.
- `pdm-health.timer` runs every 5 minutes: services (`MONITOR_SERVICES`), disk use on `/` and the data disk, `api/health` and Gitea `api/healthz` through Cloudflare, and certificate days for both hosts. It reports a failure after 2 failed runs in a row. No report for 15 minutes also sends an email.
- `pdm-backup run`, `check` and `lock-test` report start, exit code and the last log lines to their own checks. A failure or a missed night sends an email.
- The monthly restore test time is now config (`BACKUP_RESTORE_DAY`, `BACKUP_RESTORE_TIME`), same as before (2nd, 05:00).
- Tested 2026-11-30: all three checks up after a real backup and lock test, `check.sh --test-email` sent a test failure.
- RUNBOOK has a new "Second admin" checklist (secrets in a shared password manager, Tailscale, accounts).
- New config keys: `HEALTHCHECKS_API_URL`, `MONITOR_*`, `BACKUP_RESTORE_DAY`, `BACKUP_RESTORE_TIME`. New secret: `HEALTHCHECKS_API_KEY`.

## Better parts library, add-in 0.9.29

- The website is the main tool: many people cannot use the add-in. The add-in gets no feature the website lacks, except inserting into an assembly.
- Website **Library** page (`/library`, in the menu under Vault):
  - search by name, number, vendor or vendor part number
  - categories with counts, a vendor filter, and **Recent** (kept in the browser)
  - cards with the preview, the copy part number button, vendor page link and download
  - **Download <category>** gets one category as a ZIP
  - **Add a part**: upload a vendor STEP or ZIP (or paste a link) with vendor, part number, name and category
  - **Waiting to be added** lists requests, with try again and cancel for the person who asked or an admin
- Add-in **Library** tab: one search box over the whole library, categories with counts, **Recent** (last 8 inserted), bigger previews, and a right-click menu with Data card, Open vendor page and Copy part number. Click or drag inserts as before. **Add a part** uses the same queue as the website. When parts are waiting, it shows **Make them now**: the add-in takes each request, converts the STEP in SOLIDWORKS, checks the part in and tells the person who asked.
- Portal API:
  - `GET /api/library` lists every library, Field and KoP part with group, category, card name, vendor, vendor part number, material, source link and preview. It sends an ETag and answers 304 when nothing changed.
  - `GET /api/library/categories`.
  - `/api/library/requests`: list, create, `PUT {id}/file`, `GET {id}/file`, `claim`, `finish`, `retry`, delete. A claim not finished in 30 minutes goes back to waiting. The table is `library_requests` (migration `LibraryRequests`). Files are kept under `PORTAL_DATA_DIR/files/library-requests` until the part is made.
- Library layout: new parts go in category folders: `Library/Electronics/{Motors, Motor controllers, Sensors, Power and control}`, `Library/Motion/{Gearboxes, Swerve, Wheels, Sprockets and chain, Pulleys and belts, Gears, Bearings, Shafts and hubs}`, `Library/Structure/{Tube and channel, Brackets and gussets}`, `Library/Hardware/{Screws, Nuts and washers, Rivets, Standoffs and spacers, Shaft collars, Bearings}` and `Library/Other`. The 24 older parts stay where they are, so assemblies keep working, and the API picks their category from the name.
- Catalog `vault-seed/library.json`: 23 REV parts (18 new: NEO 2.0, NEO Vortex with SPARK Flex, SPARK MAX, Servo Hub, PDH, Pneumatic Hub, Radio Power Module, Blinkin, Through Bore Encoder, Color Sensor V3, Magnetic Limit Switch, Touch Sensor, 2m Distance Sensor, MAXPlanetary 3:1 and 5:1, 4in EasySwerve, MAXSwerve 15T input kit, MAXSwerve wheel) and 82 hardware fit models (63 new: #8-32, #10-32 and 1/4-20 socket and button head screws, nylock nuts, #8 nut and washer, more rivets, 1/2 and 3/8 hex flanged bearings, FR8, 1/2 and 3/8 hex shaft, 1/2 hex spacers, #10-32 standoffs, hex shaft collars). Only REV allows script downloads. The other vendor stores block scripts (403), so those parts come in through Add a part. `LIBRARY_MAX_MODULE_MB` went from 50 to 75 so the 4in EasySwerve (74 MB as a SOLIDWORKS part) fits. It is still under the 95 MB file limit.
- New script `scripts/Add-LibraryEntry.ps1` adds a vendor part to the catalog with a pinned SHA256. The CAD code moved from `scripts/LibraryCad.cs` into the add-in (`addin/Pdm.AddIn/Cad/LibraryCad.cs`), so the script and Add a part use the same code. New hardware shapes: `hex`, `hexbore`, `flange`, `hexflange`.
- Fix: parts checked in by `Update-Library.ps1` had no website picture or 3D view (`pdm.exe` cannot make them). The script now makes them in its SOLIDWORKS session and uploads them, also for older parts. The maintenance scripts now open a fresh connection for each portal call, because reused connections were closed by Cloudflare.
- Fix: the Field and KoP subsystem code is now FK everywhere, as DESIGN.md says (it was FD in `config/vultr.env` and the live vault). `vault-seed/organize-vault.sh` renamed it in the live vault settings. No file used FD.
- New config keys passed to the add-in: `LIBRARY_MAX_PART_MB`, `LIBRARY_MAX_MODULE_MB`, `LIBRARY_MAX_DOWNLOAD_MB` (already in config, now also in `pdm.settings.json`).
- Checked: portal unit 110 and full suite 140 passed (new library list, ETag and request flow tests), web unit tests passed, Playwright 27 passed and 1 skipped (the G12 test, as before; new library search test), add-in unit tests 70 passed. Live: `/api/library` answers with ETag and 304, `/api/library/requests` and `/api/library/categories` answer. 0.9.29 is on the update feed (0.9.29 only raises the module limit the add-in uses).
- Live vault: 105 library parts, all released at A, 81 of them new (LB-0026 to LB-0116, with gaps where a try failed). All have the website picture and 103 have the 3D view. The MAXSwerve 15T input kit and the EasySwerve have 3D views over `PORTAL_MAX_PREVIEW_MB` (50), so they only have the picture. `Update-Library.ps1` now skips a 3D view over that limit and logs it.
- `Test-Library.ps1 -PartNumber REV-21-1653,REV-11-2158,REV-31-1557` passed: a second account's fresh clone got the assembly and all three new parts, and SOLIDWORKS 2026 SP4.1 resolved every reference. Fixed: started from Git Bash it found the wrong bash.exe. `Get-PdmBash` in `scripts/Lib.psm1` now looks upward from git.exe, and `Test-Library.ps1`, `Set-PdmTestAccounts` and `release-addin.ps1` use it.
- The admin clone under `%LOCALAPPDATA%\6147 PDM\library-work` still pointed at the old hera server. It was deleted and a fresh clone was made.

## Public repo, GitHub builds, add-in 0.9.26

- The repo is public at https://github.com/LukeGus/6147-GIT-PDM under the MIT license (`LICENSE`). Before that, Gitleaks 8.30.1 found no secrets in all 101 commits, and history was rewritten to remove a screenshot with a teammate's full name. The screenshot test now masks names.
- Goal: free code signing from SignPath Foundation, so Windows Smart App Control stops blocking the add-in. Applied on 2026-11-29, waiting for an answer. They want proof the project has users, so it may be turned down. Backup plan: Azure Trusted Signing (paid).
- `docs/CODE_SIGNING.md` (policy, roles: Luke for all three) and `docs/PRIVACY.md`. The README links both and says where to download.
- `.github/workflows/addin.yml`: builds, runs the 56 unit tests and makes the three installers on GitHub's Windows runners. A `v<version>` tag makes a GitHub release. Signing steps are ready and turn on when the SignPath variables are set (see RUNBOOK). Artifact configs in `.signpath/artifact-configurations/`.
- The add-in no longer ships Dassault's interop DLLs. It builds against the SolidWorks.Interop 32.1.0 NuGet packages (signed by Dassault) with embedded types, so it builds without SOLIDWORKS. `IsActiveTab` and `GetTaskpaneViewWndx64` are late bound because they are newer than 2024.
- Fix: a part's material from a print profile could fail with "could not assign" when SOLIDWORKS had more than one `pdm-materials` folder in its material locations (for example after a test vault). The current vault's folder now goes first and other vaults' folders are removed.
- Fixed stale CAD test scripts: `Test-CadHost.ps1` and `Test-InstalledAddin.ps1` now call the current `SwSession.Start` and `ExportShop`, use the interop DLLs from the SOLIDWORKS install, and the installed test opens SOLIDWORKS normally (a worker session skips the add-in on purpose). `Test-CadHost.ps1` puts the material locations back when done.
- New config keys: `ADDIN_INNO_SHA256`. New script: `scripts/Install-InnoSetup.ps1`. `release-addin.ps1 -Stage <folder>` packages an existing (signed) build.
- Checked: 56 unit tests pass. `Test-CadHost.ps1` passed in SOLIDWORKS 2026 SP4.1 with the new build. 0.9.26 MSI installed on Luke's PC, and `Test-InstalledAddin.ps1 -ExpectedVersion 0.9.26` passed (add-in loaded and started). No `SolidWorks.Interop*` files in the install folder.
- Fixed in 0.9.27: at SOLIDWORKS exit the add-in logged `Refresh: ObjectDisposedException` when a refresh was still running. Checked with `Test-InstalledAddin.ps1 -ExpectedVersion 0.9.27`: no error at exit.
- GitHub release v0.9.26 (unsigned) was built by the workflow: https://github.com/LukeGus/6147-GIT-PDM/releases/tag/v0.9.26. The workflow passes on GitHub's `windows-2025` runner. Fixed on the way: a unit test that failed with short 8.3 TEMP paths, and the Inno Setup install folder quoting.
- 0.9.27 is on the team update feed (the GitHub release files, published 2026-11-29). The SignPath application was sent on 2026-11-29. GitHub can still show the old commits by their exact ID until GitHub Support removes them.
- Pinned: actions/checkout v7.0.1, actions/upload-artifact v7.0.2, signpath/github-action-submit-signing-request v3.2 (by commit), Inno Setup 7.1.1 x64 (SHA256 in config, signed by Pyrsys B.V.).

## Behind the Cloudflare proxy

- `git.tonkabots.site` and `pdm.tonkabots.site` are proxied by Cloudflare (orange cloud, free plan), set up by `server/cloudflare/run-setup.sh`. Settings: SSL Full (strict), minimum TLS 1.2, Always Use HTTPS off.
- Firewall: TCP 80 and 443 only from Cloudflare's 22 IP ranges. UDP 443 is closed. Tailscale is unchanged.
- Caddy: `trusted_proxies` Cloudflare ranges, `client_ip_headers CF-Connecting-IP`, and `header_up X-Forwarded-For {client_ip}` to Gitea and the portal, so both see the real client.
- fail2ban: the `pdm-gitea` jail bans with the new `pdm-cloudflare` action (Cloudflare IP Access Rules). Its token is in a root-only header file, never on a command line.
- Caddy uses a Cloudflare Origin certificate for both names (ECC, 15 years, valid until 2041-11-26), so there is nothing to renew or check. `server/cloudflare/origin-cert.sh` makes the key on the server (it never leaves) and gets the certificate from the Cloudflare API. `server/gitea/run-setup.sh` runs it while `CLOUDFLARE_PROXY=true`. With the proxy off, Caddy goes back to Let's Encrypt by itself.
- The first switch took both sites down for about 2 minutes (error 521): openssl made the key owner-only, so Caddy could not read it. Fixed on the server at once, then in the script (`chmod 640`, group caddy). `setup.sh` now stops before touching Caddy if the caddy user cannot read the certificate or key.
- 95 MB limit per file, because Cloudflare stops uploads over 100 MB: new `LFS_MAX_FILE_MB=95` (add-in refuses bigger files before uploading, new integration test), `PORTAL_MAX_CHECKIN_MB` 300 to 95, `PORTAL_MAX_SHOP_FILE_MB` 200 to 95, `LIBRARY_MAX_FIELD_MB` 250 to 95. The biggest vault file is 44 MB.
- New config keys: `CLOUDFLARE_ZONE`, `CLOUDFLARE_PROXY`, `CADDY_ORIGIN_DIR`, `LFS_MAX_FILE_MB`. New secrets: `CLOUDFLARE_API_TOKEN`, `CLOUDFLARE_F2B_TOKEN`.
- Checked: `server/cloudflare/check.sh` all 12 pass (both sites through Cloudflare, ports 80 and 443 closed to direct connections, Gitea logs the real client IP, a fail2ban ban appears in Cloudflare and the unban removes it, origin certificate 5474 days left). `scripts/test-server.sh` 124 pass through Cloudflare, including the 50 MB LFS upload at 2.6 MB/s. `infra/container/check.sh` passes.
- Add-in 0.9.25 is published (feed serves it). It refuses files over 95 MB before uploading. Older add-ins still work; they would only get an unclear error for a file over 100 MB.
- Also passed after the switch: add-in suite 72 (with the new size test), portal suite 120, Playwright 26 passed and 1 skipped (the admin test now expects three word temporary passwords), backup check.
- Not tested: a real upload over 100 MB through Cloudflare (it is documented to fail with 413).
- Windows Defender on Luke's PC flagged Git Bash when a quick manual test fetched the PC's public IP and probed the login page. The check now does that probe from the server instead.

## Passwords at least 12 characters

- Gitea `[security] MIN_PASSWORD_LENGTH = 12` (config `GITEA_MIN_PASSWORD_LENGTH`). It counts when a password is set or changed, so old passwords keep working until the next change. No leaked password check (Luke's choice).
- Temporary passwords from the portal Admin page and `scripts/add-member.sh` are now three words and two digits (for example `bark-gear-fern-47`, at least 13 characters).
- Checked on the live server: an 11 character password gets 400 "password must be at least 12 characters", a 17 character one is taken. Portal unit tests 92 pass, including a new check that 2000 temporary passwords are all long enough.
- Deployed: Gitea settings (`server/gitea/run-setup.sh`) and portal API release `20261129-195952`.

## Test accounts blocked

- `pdm-test-a`, `pdm-test-b` and `pdm-e2e` cannot sign in except while a test runs (`scripts/test-accounts.sh`). Test scripts call `pdm_with_test_accounts` (bash) or `Set-PdmTestAccounts` (PowerShell), which turns them on and blocks them again at the end, also on failure.
- Found: Gitea's "prohibit sign in" blocks passwords on the web, the API and git (401) and tokens on the API (403), but an old token still works for git over HTTP. Making the account inactive does not stop it either. So `off` first deletes every token and OAuth grant of these accounts, then blocks them.
- Checked: when blocked, the password gets 401 on the API and on git for all three, and they have 0 tokens and 0 OAuth grants. `scripts/test-server.sh` passed all 124 checks and left them blocked. Playwright (desktop) 21 passed, 1 skipped. Portal suite 119 passed and the 2 tokens it made were deleted at the end. A test that fails (exit 3) still leaves them blocked.

## Nightly backups to Cloudflare R2

- restic 0.20.0 backs up the server every night at 03:30 (server time, America/Chicago) to the R2 bucket `6147-pdm-backup`, folder `restic`. Encrypted on the server before upload with `RESTIC_PASSWORD`.
- What goes in: `/var/lib/gitea` (repos, LFS, Gitea data), `/var/lib/pdm-portal` (files, keys, repos, without `staging`), `/srv/6147-pdm` (add-in feed), `/etc/gitea`, `/etc/pdm-portal`, and dumps of the `gitea` and `portal` databases plus the database roles (no passwords). `portal_test` is left out.
- Kept: every backup for 31 days, then one per month for 12 months. Unused data is pruned on Sundays.
- R2 bucket lock (`server/backup/run-bucket.sh`): `restic/data/`, `restic/snapshots/`, `restic/keys/` and `restic/config` cannot be deleted or changed for 30 days, even with the server's R2 key. restic's index and lock files stay unlocked so restic can run. The index can be rebuilt from the data (`restic repair index`).
- The server's R2 key is an Account API token, Object Read & Write on this bucket only.
- Monthly test (2nd of the month, 05:00): reads 10% of the backup data, restores the latest backup to `/mnt/pdm-data/restore-test`, loads both database dumps into scratch databases and compares their tables with the live ones, compares every LFS file with the live copy, runs `git fsck` on every repo, then deletes it all. Then a lock test writes a file and checks the server's key cannot delete it.
- First run on 2026-11-29: 7748 files, 1.765 GiB, 1.271 GiB stored, 1 min 23 s, 661 MB memory peak. The second run sent 3 changed files (257 KiB) in 13 s.
- `bash server/backup/check.sh --restore` passed: gitea 117 tables, portal 20 tables, 144 LFS files matched, 5 repos fsck clean, the lock refused the delete (HTTP 409).
- Cost: R2 is free up to 10 GB a month, then $0.015 per GB. Downloads (restores) are free.
- Not tested yet: a full rebuild of a new server from the backup. The steps are in the runbook.
- New config keys: `BACKUP_*`, `RESTIC_VERSION`, `RESTIC_SHA256`, `RESTIC_GPG_FINGERPRINT`, `WRANGLER_VERSION`. New secrets: `RESTIC_PASSWORD`, `R2_ACCOUNT_ID`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`.

## TLS fix for SOLIDWORKS (add-in 0.9.24)

- Sign in failed inside SOLIDWORKS with "Could not reach the server". SOLIDWORKS has no .NET config file, so code in its process gets the old TLS 1.0 default, and the server only takes TLS 1.2 or newer. The tests passed because the test runner is its own .NET 4.8 program. `PdmSession` now turns on TLS 1.2 for the process.
- The add-in's offline messages say "Check your internet connection" instead of Tailscale.
- `Test-CadVault.ps1 -HandsOn` no longer turns Tailscale off to go offline (the server is public now). It points the test clone at an address that never answers, then puts it back. The CAD test project builds. A full run needs SOLIDWORKS closed.
- `release-addin.ps1` finds Git Bash from both PowerShell and Git Bash.
- The feed served 0.9.24. 56 add-in unit tests pass.

## Moved to a public Vultr server (add-in 0.9.23)

- The PDM now runs on a Vultr VPS (`6147-pdm`, Debian 13, 1 vCPU, 2 GB RAM) instead of CT 104 on hera. It is on the internet:
  - Portal: https://pdm.tonkabots.site/ (API at `/api`, add-in feed and download page at `/updates/`)
  - Gitea: https://git.tonkabots.site/
  - Caddy gets Let's Encrypt certificates and sends http to https.
- Only TCP 80 and 443 (and UDP 443, UDP 41641 for Tailscale) are open. Admin SSH is Tailscale SSH only (`ssh pdmadmin@100.126.255.55`). OpenSSH is off. See "Server (Vultr)" below.
- All live data is on the 200 GB volume at `/mnt/pdm-data` (bind mounts). Backed up every night to Cloudflare R2 (see "Nightly backups" above).
- `scripts/migrate-server.sh` moved everything: the `gitea`, `portal` and `portal_test` databases, repos, LFS, portal keys, previews, shop files and the feed. All 6527 files matched their SHA256. Users, repos, LFS objects (108), locks (1), OAuth apps, tokens, webhooks, portal rows and every repo's refs matched CT 104 exactly. Existing passwords and tokens work.
- `admin-setup.sh` pointed the portal sign in at the new URL, so Gitea gave the portal a new `PORTAL_OAUTH_CLIENT_SECRET` (in the secrets file).
- Everyone signs in once more, because sign ins on PCs are tied to the server address.
- Add-in 0.9.23:
  - It uses the new URLs.
  - Updates use normal Windows HTTPS trust (no pinned CA, new `released` setting).
  - An existing clone that points at the old address is moved to the new one by itself (`VaultSetup.FollowServerAsync`).
  - The credential helper answers with the server's own scheme.
- 0.9.22 and older pinned the old private CA, so they cannot update by themselves. Install 0.9.23 by hand once. Installed on Luke's PC. Luke's clone moves on the next SOLIDWORKS start after he signs in.
- Portal API: trusts Caddy's `X-Forwarded` headers (loopback only), so cookies get the Secure flag.
- Gitea:
  - `DOMAIN` is the Gitea host.
  - `COOKIE_SECURE` is on, Swagger is off, and only Caddy is trusted as a proxy.
  - fail2ban jail `pdm-gitea` is on. Tested: a failed web sign in counts against the real client IP.
- Web text "Check that Tailscale is on" is now "Check your internet connection".
- Fixed a search box bug the faster server exposed: a close timer left over from the last blur could close a new search's results.
- PostgreSQL is tuned for 2 GB: shared_buffers 256 MB, effective_cache_size 768 MB, maintenance_work_mem 64 MB. max_connections stays 100, because the portal test with 50 parallel requests ran out of slots at 50.
- hera cleanup:
  - CT 104, its disk and the Debian template were removed from hera, together with the 10.10.10.11 host key on Luke's PC.
  - `config/hera.env` and `infra/hera/` were deleted.
  - Nothing else on hera was touched.
- Checks:
  - `infra/container/check.sh`: all pass, also after a reboot (mounts came back).
  - `scripts/test-server.sh`: 124 checks pass, including the public port checks, the http to https redirect, HSTS, the hook, locks, a website check in and the 50 MB LFS round trip at 3.2 MB/s up.
  - Playwright: 26 pass, 1 skipped (G12).
  - Add-in suite: 71 pass, including integration against the new server.
  - Portal suite: 119 pass.
  - Unit tests: 56 add-in and 26 web.
- The server runs API `20261129-145034-b1c2246d72-dirty`, web `20261129-150613-b1c2246d72-dirty`, Gitea 28.4.0, Caddy 2.11.9 and PostgreSQL 17.12. The feed serves add-in 0.9.23.
- Not done yet:
  - Nothing from the move itself. Luke signed in on 0.9.24, his clone moved by itself and a check in from SOLIDWORKS worked.

## Easier website work (add-in 0.9.22)

- A second browser download is saved as `Name (1).SLDPRT`. Check in now drops that copy number, so the file matches its vault name and nobody has to rename it.
- Weight: the data card shows where the weight came from (from the material, from SOLIDWORKS or typed in). **Edit data card** has a Weight choice for each configuration: work it out from the material, or type it in pounds. A typed weight wins until it is set back. Add-in 0.9.22 copies a typed weight into SOLIDWORKS (mass override) at the next check out, and clears it when it is set back.
- A part made and checked in only on the website has no model volume, because only SOLIDWORKS can measure it. Its weight says "Not known yet" until someone types one or checks it in once with the 6147 tab. File 968 (`6147-27-SH-0102 Cayden`) was like this.
- Shop files are optional for a website release. The release no longer waits for them, **Made** in Done can always be ticked, and **Add shop files** stays on the Releases tab.
- Home only shows messages (when there are any), My check outs and Recent activity.
- Checks: 91 portal unit tests, the 6 website integration tests plus the Shop and website release tests, a real "(1)" upload round trip in the website check in test, 55 add-in unit tests (including the new weight copy test), 26 web unit tests, 25 Playwright tests (the speed test hit 1003 ms on Downloads once and passed on rerun). The weight copy into SOLIDWORKS was not run in SOLIDWORKS yet. CT 104 runs API `20261129-124430-8c4926ddf5-dirty` and web `20261129-125732-8c4926ddf5-dirty`. The feed serves add-in 0.9.22.

## Working from the website, and the new portal layout (add-in 0.9.21)

- Everything a student does in the 6147 tab now also works on the portal, for PCs that cannot install the add-in. See [DESIGN section 12](DESIGN.md#12-working-from-the-website).
  - **Check out** and **Undo** on a file page make or drop the student's own LFS lock.
  - **Download to edit** gives a part, or a zip of an assembly or drawing with every file it uses in vault folders. **Download folder** on Browse zips a whole folder.
  - **Check in** takes saved files or a Pack and Go zip. It checks names, content and that the file changed, shows the data card, and pushes one commit as the student with `-o pdm-client=web`. The server hook checks it like any push. 3D previews still come from check ins in SOLIDWORKS.
  - **New file** gets a number, the team template and the exact name to save with. Each folder in Browse has **New file** and **Upload files** for that folder. **More** on a file page has Release new revision (with upload slots for STEP, STL, DXF and PDF), Make a copy, Move or rename (only when nothing uses the file) and Delete. History has **Make this the newest**. Deleted has **Restore**.
  - **Ask to check in** sends the holder a message. Messages show in the bell in the top bar and on Home. A broken check out also sends one.
- New layout: a grouped sidebar (My work, Vault, Team, no separate Search page since the box at the top does it), Downloads as a small button by the theme switch, Home as "My work" (check outs with actions, messages, unused numbers), a full Activity page with filters.
- The add-in copies a data card changed on the website into the SOLIDWORKS file at its next check out (`WebCardSync`).
- Web sign in now asks for `read:user write:repository` and keeps the tokens encrypted (`user_tokens`). Everyone signs in once more after this deploy.
- New config keys: `PORTAL_MAX_CHECKIN_MB` (300, also the Caddy `/api` body limit), `PORTAL_WEB_CLIENT` (`web`). The portal also gets `VAULT_PATH` and `ADDIN_TEMPLATES_DIR`. Migration `WebWork` adds `user_tokens`, `checkout_notes` and `notifications`.
- New API: `POST/DELETE /api/files/{id}/checkout`, `GET /api/checkin`, `POST /api/checkin/upload`, `POST /api/checkin`, `POST /api/files/{id}/rollback|copy|move|ask|web-release`, `GET /api/files/{id}/release-plan`, `GET /api/releases/{id}/exports`, `POST /api/deleted/{id}/restore`, `GET /api/files/{id}/download-set`, `GET /api/tree/download`, `GET /api/card-rules`, `GET /api/templates`, `GET /api/notifications`, `POST /api/notifications/read`, and `user` and `type` filters on `/api/activity`.
- Smaller data card everywhere: Description is now Name (also in the title block and BOM templates), and Vendor, Vendor PN, Finish and Notes are gone. Old cards with Description still read as Name. Material is picked from the team material list and sets the weight from the saved model volume. Processes are an admin setting like subsystems, now 3D print and Machined. `vault-seed/migrate-card-fields.sh` moved the vault over.
- **Edit data card** on a file page saves the card without a check out. **New file** downloads the team's empty part or assembly already named with its new number. Check in gives a number to new files that have none and has a real folder list. Copy works for assemblies too, and Move or rename works for any file (cards of the files that use it are updated).
- Templates rebuilt with `scripts/Build-CadTemplates.ps1` (Name in the title block and BOM, plus the two empty files) and released as `release/templates/C`. Fixed the builder, which broke when `SwSession.Start` got more parameters.
- **Check out and download** is one click now.
- Checks: 84 portal unit tests, 6 website integration tests and the other integration groups when run one at a time (a single batch still stalls, as before), 55 add-in unit tests, 23 web unit tests, 24 Playwright desktop and phone tests, `vault-seed/test-seed.sh`, and `scripts/test-server.sh` all checks, including a website check in through the server hook. CT 104 runs API `20261129-032106-59c26b966b`. The feed serves add-in 0.9.21. Templates `release/templates/C` are tagged.

## WireGuard access, the machine setup link and a check in fix (0.9.19, 0.9.20)

- Luke's WireGuard server runs in VM 100 (10.10.10.10). hera sends UDP 51820 to it. Clients get 10.8.0.x and reach CT 104 from 10.10.10.10, so the CT firewall already lets them in. Checked from Luke's PC over WireGuard: the portal, Gitea and the update feed all answered, and CT 104 saw the connections come from 10.10.10.10. While Tailscale is on, Windows still prefers Tailscale for 10.10.10.0/24.
- fail2ban now never bans `SSH_TRUSTED_IPS` (10.10.10.10), since every WireGuard user shares that address.
- The private download page now links the machine setup MSI as step 1 and the student MSI as step 2. The student MSI's message on a PC without machine setup now says to run the Machine .msi from that page.
- Fixed in 0.9.20: a file you had checked out but never downloaded on this PC (for example made from another clone) showed up in Check in, and Git failed with "Git stopped with an error (add)". Check in now leaves those files out, and checking one in directly says to choose Get latest first.
- Checks: 50 add-in unit tests passed for both releases, including a new status test.
- The private feed serves add-in 0.9.20.

## Keep working after a release, and the check out prompt (0.9.18)

- A release no longer freezes the file. Rev A is tagged and goes to Done, and people can keep checking the file out and in. The next release (rev B) is tagged from the newest check in and replaces rev A in Done. Rev A shows "Replaced by rev B" in the portal and stays in history. Releasing the same check in twice is refused.
- The add-in has **Release new revision** on released files and no longer shows **Revise**. Rename, move and delete work on released files too. The portal file page says when a released file has changed since its release. Files revised with the older Revise action keep its rules until they are checked in or released.
- Fixed: after a check in or undo, a file that was still open in SOLIDWORKS stayed editable, so editing it never asked you to check it out. The add-in now sets the open file back to read-only, and an edit to any vault file you have not checked out asks you to check it out (or says who has it).
- Fixed: a model that was deleted and restored lost its earlier releases in its release list, so the add-in picked the wrong next letter. Model releases are now also matched by part number.
- Checks: portal API suite 78 tests (4 that failed during the run passed on rerun; a hook was briefly on the test repo), add-in suite 64 tests (the Windows credential test failed once in the full run and passed alone), 20 web tests, `scripts/test-server.sh` all checks, and `Test-CadVault.ps1 -G12` all 66 SOLIDWORKS checks. The SOLIDWORKS run covered changing and checking in a released part, the open part going read-only after check in, and rev B replacing rev A for the part and its drawing.
- CT 104 runs API `20261125-220054-74a318dfcf` and the matching web release. The private feed serves add-in 0.9.18. The G12 test repo and its portal records were removed after the run.
- `Test-CadVault.ps1` was out of date after the 0.9.6 and 0.9.7 UI changes and the folder rename. It now uses PLA, fills the card through Data card, skips old test library folders, waits longer for background previews and for automatic Get latest, reads the Library rows, and accepts display names in lock messages.

## File pane background while dialogs are open (0.9.12)

- Windows painted the disabled file tree and search results with light backgrounds while an add-in dialog was open or an operation was loading. Both controls now keep the pane theme. The task pane uses the default WPF renderer again.
- Both rendering checks failed against the old styles and passed with the fix. All 48 add-in unit checks passed. The packaged controls passed background and scrolling checks at 150% scaling.
- The private feed serves 0.9.12. The pilot verified the downloaded installer and queued it for normal SOLIDWORKS exit.

## Automatic updates without Windows CA setup (0.9.11)

- The private feed serves 0.9.11. Its installer bundles the public CA so the updater can validate the feed without installing a Windows root certificate. Browsers and older add-ins still use Windows certificate trust.
- Windows checks accepted a bundled CA missing from the trust store and rejected the wrong hostname, an unrelated CA and a substituted CA file. The packaged updater also reached the live feed, and the previous updater installed 0.9.11 on the pilot PC with the correct bundled certificate.

## Done tab and pane redraws (0.9.10)

- The released-parts view is called Done in SOLIDWORKS and in the portal. The portal still opens it at `/shop`. Web release `20261124-195508-d358cd5e68` passed live desktop and phone checks for Done and Done history. API release `20261124-195353-d358cd5e68` passed its health check.
- The add-in task pane applies the SOLIDWORKS theme to its host windows and uses software rendering for the pane. The hosted menu, progress and theme switch passed locally. The white flash still needs a visual check inside SOLIDWORKS.
- The private update feed serves 0.9.10. The pilot PC verified the downloaded installer checksum and queued the update for normal SOLIDWORKS exit. The minimum supported version is 0.9.2.

## Windows download and setup (0.9.9)

- The private download page shows the current version and a single Windows EXE link. School IT can download the machine MSI by its direct URL.
- Interactive setup confirms success with “6147 PDM is installed.” All 46 add-in unit checks passed, and the live EXE matched the packaged checksum.

## Portal weight display and add-in footer (0.9.8)

- Web release `20261124-163348-b64770d7b4` shows file and configuration weights in pounds and accepts pounds for print calibration. The Materials page labels slicer settings and notes separately. The Reopen action has spacing beside the name in Shop history.
- Browser checks verified the displayed weights, pounds-to-grams calibration, and Reopen spacing on desktop and phone. The add-in footer passed signed-in and signed-out checks without the server address.
- The private feed serves 0.9.8. The pilot verified the downloaded installer while the current SOLIDWORKS session stayed open. Installation is queued for normal exit.

## Pane navigation (0.9.7)

- Files, Library, and Shop have their own tabs. New file and Check in sit with Search files. Check out, Data card, and History appear with file details. Get latest and Deleted files are direct actions at the bottom of the pane.
- The pilot verified the 0.9.7 download while SOLIDWORKS stayed open. Portal web release `20261124-162551-6049a5c793` includes the updated recovery instructions.
- The packaged pane passed navigation and selected-file action checks at widths of 235 and 350 DIPs. All 46 add-in unit checks and 20 portal web unit checks passed.

## Usability release (0.9.6)

- The SOLIDWORKS pane has search, one-step creation, a direct data card action, automatic downloads with exclusions, and a Shop view. The tree shows seasons and short labels. Library previews load after the component rows.
- The portal has Downloads and Materials pages, waits for sign-in before loading protected pages, and archives completed Shop jobs per release. The vault keeps existing CAD paths. The current season owns its Field and Kit of Parts folders.
- SOLIDWORKS mass and measured overrides are tracked per configuration. Shared print profiles support calibration from a weighed sample and CAD volume. The revised ANSI A template gives linked titles more room.
- The pilot tested the 0.9.6 update from 0.9.5, installed it after a normal SOLIDWORKS exit, and kept its vault and reference settings. On first activation at 150% DPI, the pane filled its space without a resize. Searching by number and pressing Enter opened a real vault part read-only.
- CT 104 runs API `20261124-155752-2d0928277f` and web `20261124-160353-c44b5a40d9`. Vault commit `7510534` carries the verified `release/templates/B`. The vault migration removed README-only legacy folders.
- The shared material catalog offers ABS and PLA filament. Vault head `179bb8c` removes the empty 2027 KoP folder.
- Real SOLIDWORKS tests checked the long-title ANSI A PDF, drawing view extents, and a 0.40 kg measured part in an assembly. The portal API tests passed, including Shop archival and recalibration. The checked-out file tests confirmed an offline queued edit stays on its original PC after the checkout is released.

- The deployed server and vault checks passed, including the 50 MB LFS checksum. Playwright passed 22 desktop and phone checks. The optional G12 Shop fixture was skipped. The portal also recovered from a simulated 503 during startup and sent a signed-out visit to Gitea sign-in.

## Final review (G14)

G14 is done. All server, add-in, portal and SOLIDWORKS checks passed, including the separate Windows login rehearsal. Team access waits until the server moves.

- See [the gate review and test results](test-report.md#g14-evidence-by-gate) for the checks against the plan and design.
- CT 104 runs portal release `20261124-124446-9bb85524ca` with normal settings (no rehearsal repo). Gitea 28.4.0, PostgreSQL 17.12 and Caddy 2.11.9 are on their configured ports. Caddy retries startup if the private IP is late. The portal waits for Gitea before indexing.
- The portal requires a team sign-in for its API data and spec. The health and add-in version checks and the sign-in routes work before login. The Gitea webhook and release check use loopback and their own secrets. The admin setup token now has four specific scopes. The old full-access token was removed.
- The add-in feed now serves 0.9.5 at `https://10.10.10.11:8443/updates/`. The downloaded installer matched the feed's SHA256. SOLIDWORKS 2026 SP4.1 loaded 0.9.5 and kept its vault and reference search settings.
- The full portal API suite passed all 74 tests in 8 minutes 27 seconds on the refreshed code. The old four minute runbook estimate was too low on this connection. The add-in suite passed all 60 tests, and the web unit suite passed all 20 tests. SOLIDWORKS opened the library check assembly with all three references from the second Gitea user's fresh clone.
- `scripts/test-server.sh` passed on CT 104, including both sign-ins, the hook and release checks, vault index, and the 50 MB Git LFS checksum. A live firewall check also passed from inside and outside the private subnet.
- Playwright passed 24 desktop, phone, and screenshot tests. The separate G12 Shop scenario needs a rehearsal release number. The seven timed pages were ready in 355 to 373 ms.
- Two fresh builds of CT 105 at `10.10.10.12` came up after reboot and passed `scripts/test-server.sh`, including the 50 MB Git LFS round trip. CT 105 was removed after each pass. The live vault data stayed on CT 104.
- Gitleaks 8.30.1 found zero leaks in the project and vault histories or the staged changes.
- The separate Windows login rehearsal passed. A temporary standard Windows account ran B's vault clone and SOLIDWORKS. All 17 checks passed: the lock dialog named B, A's open assembly picked up B's 9 mm edit, and A's 12 mm offline edit reached B byte for byte after a real Tailscale disconnect.
- The hands-on checks passed in SOLIDWORKS: dragging a library part into an assembly, the outside-vault warning after a real insert, and the newer SOLIDWORKS version message.
- The rehearsal cleanup left B's SOLIDWORKS running, which locked a temp folder. B now waits for SOLIDWORKS to close and stops it after 60 seconds. The runner waits for B and retries the delete. A repeat run left nothing behind.
- Cleanup: removed the temporary Windows account, its profile and password, the test clones, the shared installer folder, and the `pdm-g12-test` repo with its portal records. The portal was redeployed with normal settings. Health answered 200 and `scripts/test-server.sh` passed all checks, including the 50 MB Git LFS round trip.
- Team access is still limited to Luke.
- Luke confirmed the team roster and backups are deferred. Tailscale is temporary admin access while the server stays at its current location. Decide on private team access after the device moves.

## Guides and roster setup (G13)

- [Team guide](guide/TEAM-GUIDE.md), [cheat sheet](guide/CHEAT-SHEET.md), [admin guide](guide/ADMIN-GUIDE.md) and [runbook](RUNBOOK.md) cover student setup, daily CAD work, accounts, recovery and updates. The team guide and cheat sheet are together on a [ChatGPT Page](https://chatgpt.com/space/page_106781fb0ee481918dbb051aeb7d3e69) with three screenshots.
- `scripts/add-member.sh` creates a local Gitea account and adds it to Team or Team and Admins. It saves the temporary password by name in the admin PC's secrets file. The portal can add, reset and turn off accounts. New and reset passwords use two short words and two digits. A disposable account on Gitea 28.4.0 reached the required password-change screen on first sign-in. A retry kept the password and both test team memberships. The disposable account was removed.
- Portal API `20261124-104949-64f72caf3f` is live at `http://10.10.10.11/api`. The G12 add-in and download feed versions below still apply. Luke deferred the real roster. Team access is a later step.
- Both config checks, the seed checks, the portal account test and `scripts/test-server.sh` passed. The server check included a test check-in and release, lock enforcement and a 50 MB Git LFS round trip with a matching checksum.
- The full portal API suite did not finish during the G13 runs. The first run was stopped after 72 passes and the retry hit its time limit after 68 passes. Both reported zero failed assertions. All 56 unit tests passed separately, as did the account, live-event and part-number tests.

## Two-person test (G12)

- Portal API `20261124-103239-cb25bc7db1` runs at `http://10.10.10.11/api`, and Gitea uses `http://10.10.10.11:3000/`. Add-in 0.9.5 is installed and was opened successfully on Luke's PC. The private update feed serves 0.9.4.
- A model release now covers its same-number drawings. Folder delete and restore work on the CAD files and cards together. Check-in keeps the actual filename case and sends previews in the background.
- Two Gitea accounts used separate SOLIDWORKS processes and vault clones under Luke's Windows login. The lock dialog named B, the open assembly picked up B's edit, and a real Tailscale disconnect and reconnect passed.
- Removed the G12 repo and its rehearsal data. See [the G12 test report](test-report.md) for evidence and timings.

## Parts library (G11)

- Old notes from G11. The vault now has `Library` with category folders and `2027/Field` and `2027/KoP` (see the section above). New shared parts use LB numbers. Season field and Kit of Parts models use FK numbers.
- The starter list covers REV NEO V1.1, NEO 550, 3-inch MAXSwerve and MAXPlanetary parts. These are catalog choices based on Luke's inventory description. Check the exact parts and ratio on the shelf. The catalog pins the source bytes, and each converted card credits REV. See [CAD sources](notes/library-sources.md).
- The hardware models cover #10-32 and 1/4-20 screws, nuts and washers, plus rivets, bearings and shaft collars. The models are for fit checks. They are made in SOLIDWORKS without Toolbox.
- Vault head `df59a88` has 19 hardware and five vendor parts, all at revision A. Total CAD is 53.91 MiB. MAXSwerve is 43.96 MiB and uses the 50 MiB module limit. Other parts use a 25 MiB limit. A repeat import skipped all 24 released parts.
- G11 removed four active test files, six Deleted records and 24 TEMP folders. Search found none of the five test numbers as files, and there were no matching live releases or shop packages. Git history, its LFS objects and used numbers stay. Both test repos still exist.
- The portal API with admin purge is running as `20261124-071819-22c7c29c95-dirty` at `http://10.10.10.11/api`. The private update feed at `https://10.10.10.11:8443/updates/` serves add-in 0.9.4. The minimum add-in stays 0.9.2.
- The 58 add-in checks, 73 portal API checks, 20 web checks and both vault seed checks passed. The new purge test also passed on its own. It checks Admin access, retries and the index rebuild.
- `Test-Library.ps1` had the second account clone the live vault and confirmed the six cleaned paths were absent. It then checked in an assembly with the NEO V1.1, MAXSwerve and MAXPlanetary 4:1 files to `pdm-portal-test`. A fresh clone by the second account fetched the assembly and all three parts. SOLIDWORKS 2026 SP4.1 opened it and resolved every reference inside that clone.
- `Update-Library.ps1` reads the 2027 Field and KoP lists at kickoff. As of November 24 the official 2027 CAD is pending. Add the links and hashes when FIRST and SOLIDWORKS publish the files after the January 9, 2027 kickoff.

## Templates, properties and subsystems (G10)

- The 2027 subsystems are RB Robot, DT Drivetrain, IN Intake, SH Shooter, EL Elevator, AR Arm, CL Climber, EE Electrical and FR Frame. New EE files go in `2027/Robot/EE Electrical`. The old EE file and number still open from the old folder. The portal shows the new list.
- Check in needs Number, Description, Designer and Subsystem. Release also needs Material for parts, Process for parts and assemblies, and Revision set by the add-in. For COTS, fill in Vendor and Vendor PN. The portal checks the saved card before it makes a release.
- Vault check-in `fe39d0b` has six lockable LFS files in `00 Templates`. The approved tag is `release/templates/A`. A clean clone downloaded all six and matched their bytes against the seed. SOLIDWORKS 2026 SP4.1 opened the IPS templates, assigned a team material, showed revision A in the title block, and inserted the six-column BOM into an assembly drawing. The sample PDF showed the linked title block on ANSI A landscape paper.
- Version 0.9.3 is on the private update feed at `https://10.10.10.11:8443/updates/`. The portal API release is `20261123-233455-8b6a5c357a-dirty` at `http://10.10.10.11/api`. The minimum add-in version is 0.9.2.
- 58 add-in tests, 73 portal API tests, 20 web unit tests and six browser checks passed. The seed checks verify all six template files byte for byte.
- The 6147 tab made an IPS part from the approved template and filled its card. The live SOLIDWORKS test checked in its drawing and released the part at A. The drawing title block and the PDF downloaded from the portal both showed A and PETG. The PDF, STEP and STL downloads matched their listed hashes. The test used `pdm-portal-test`. Luke still needs to pick up 0.9.3 in his normal SOLIDWORKS session.

## Installer and updates (G9)

- CT 104 serves the Windows download page and update feed at `https://10.10.10.11:8443/updates/` over Tailscale. Caddy uses its own CA. The portal home page links to it. Follow the runbook to trust the public certificate.
- The unsigned student EXE is built with Inno Setup 7.1.1. The unsigned x64 machine registration MSI is built with WiX 7.0.1. The EXE installs per user under `%LOCALAPPDATA%\6147 PDM`. The MSI adds the SOLIDWORKS discovery key once per PC.
- The dev build was removed from Luke's PC. The 0.9.0 installer was downloaded over HTTPS, its hash matched, and SOLIDWORKS 2026 SP4.1 loaded the add-in. The 0.9.1 update downloaded at SOLIDWORKS startup and applied after closing it normally. The separate real CAD host test also passed.
- Version 0.9.2 updated automatically from 0.9.1, loaded on the next SOLIDWORKS launch, and kept all four vault file locations and the reference search settings. The web build is `20261123-222130-f9d9ed0a3b-dirty`.
- The portal API release `20261123-230853-f8f2f46308-dirty` enforces minimum 0.9.2. A live test repo push refused missing, old, malformed and unauthorized maintenance declarations, then accepted 0.9.2.
- 58 add-in checks, 73 portal API checks and 20 web checks passed. The add-in and API suites used dedicated Gitea test repositories.
- The real SOLIDWORKS test checked in a part, assembly and drawing under the version gate. The portal indexed them and verified released PDF, STEP and STL downloads. The settings writer uses LF line endings so the settings file can be checked in from Windows.
- A missing SOLIDWORKS prerequisite stopped setup with a plain message. A queued check-in stopped silent uninstall. Normal uninstall restored the old file locations, removed the app and shortcut, and kept the vault intact. The reinstall from the private portal loaded in SOLIDWORKS. Luke can sign in again from the 6147 tab.
- Luke confirmed that 0.9.2 installed from a standard Windows account without an admin prompt and that SOLIDWORKS showed the 6147 PDM tab.

## Add-in features (G8)

The 0.8.0 add-in has New file, Library and History on the 6147 tab. The file menu has Data card, Rename or move, Copy design, Where used, Bill of materials, Release, Revise and Delete file. History includes Deleted files and Restore. The pane also lists changes to open files and long assembly checkouts in selected subsystem folders.

G8 uses the existing URLs and ports on CT 104. The portal release endpoint accepts an optional expected revision. If another release used that letter, the server rejects the stale package before creating a tag. The deployed API release is `20261123-203917-c32417f61e`.

On Luke's PC, 58 add-in tests and 65 portal API tests passed. A separate SOLIDWORKS 2026 SP4.1 process created a solid part, assembly and drawing, edited file and configuration properties using the card, inserted a component, replaced a saved reference and opened an old assembly read-only beside the current one. The CAD tests exported PDF, STEP, STL, sheet-metal DXF and selected-face DXF (`Test-CadHost.ps1`, passed 2026-11-23).

`Test-CadVault.ps1` drives the real task pane in SOLIDWORKS against `frc6147/pdm-portal-test` with two accounts. All 26 checks passed on 2026-11-23: first check in of part, assembly and drawing; BOM and Where used; library preview and click to insert; the 3 day assembly lock notice; rename blocked by another user's lock; the newer version notice; rename and move with the saved assembly updated; copy design; release with an interrupted shop upload, then the retry finishing the same release; PDF, STEP and STL downloads matching their hashes; revise; roll back with the file open; delete of a used part; restore from Deleted files.

Fixed during that run: making the preview of an open drawing at check in could update its views and leave it marked changed, so Delete then refused. The add-in now saves that change into the same check in.

G8 verified add-in 0.8.0 in SOLIDWORKS. Click and drag to insert both passed (drag was checked in G14).

## What exists now
- The repo layout, with a one-line README in each folder (see the repo map in `CLAUDE.md`).
- `config/vultr.env` (live values), `config/example.env` (same keys, with comments), `config/secret-names.txt`.
- `scripts/lib.sh` and `scripts/Lib.psm1`: load and check config, read and write secrets by name.
- `scripts/check-config.sh` and `scripts/Test-Config.ps1`: config checks, both pass.
- `scripts/Initialize-Secrets.ps1`: adds missing secret names to the secrets file. Run once; the six Git PDM names exist and are empty.
- `docs/DESIGN.md`, this file, `docs/RUNBOOK.md`.
- The Vultr server `6147-pdm`, set up by `infra/container/run-base.sh` (data disk, firewall, admin user). `infra/container/check.sh` passes, also after a reboot.
- Git server (G3): PostgreSQL, Gitea and Caddy, set up by `server/gitea/run-setup.sh` and `server/gitea/admin-setup.sh`. See "Git server" below.
- `server/hooks/pre-receive`: refuses pushes that change files checked out by someone else, anything in `Archive/`, and (asking the portal) released files or files being revised by someone else. Installed in `frc6147/vault` by `server/hooks/install-hook.sh`. If the portal is down, check-ins stop with a plain message.
- `server/hooks/test-locks.sh` (lock test) and `scripts/test-server.sh` (all server checks). Both pass. Results: `docs/notes/lock-test.md`.
- `scripts/lib.sh` can now write secrets (`pdm_set_secret`, `pdm_ensure_secret`) and run a folder of files in the CT (`pdm_ct_run_dir`). `scripts/gitea-api.sh` has Gitea API, CLI and git helpers.
- `scripts/lib.sh` has `pdm_quote` for sending arguments over SSH.
- G4 seeded `frc6147/vault` with Git attributes, settings, schemas and the per-year folder layout. G10 added `00 Templates`. Format is in `docs/vault-format.md`.
- `vault-seed/`: the seed (`content/`), `render.sh` (fills in config values), `push-seed.sh` (adds missing seed files, never overwrites unless you name a file with `--replace`), `migrate-per-year.sh` (moved the vault from the first layout, only README.txt files), `remove-folders.sh` (removes folders that only hold README.txt files), `test-seed.sh` (checks on this PC) and `test-vault.sh` (round trip on the server). Both tests pass. `scripts/test-server.sh` now runs `test-vault.sh` too.
- `scripts/Install-DotnetSdk.ps1`: installs the pinned .NET SDK per user (no admin) into `%LOCALAPPDATA%\Microsoft\dotnet`. Done on Luke's PC.
- Portal API (G5) in `portal/api`, running in CT 104. See "Portal API" below and `portal/api/README.md`.
- `portal/api.Tests`: 37 unit tests and 10 integration tests against the real Gitea and a `portal_test` database. All pass (`bash portal/api.Tests/run-tests.sh`, about 4 minutes).
- `portal/api/gitea-setup.sh`, `portal/run-deploy.sh`, `portal/reindex.sh`. `server/gitea/admin-setup.sh` now runs `gitea-setup.sh`.
- `scripts/test-server.sh` now also checks the portal: health, OpenAPI, sign in like a browser and like the add-in, a live check-in indexed through the webhook, a release, and the hook refusing a change to the released part. All checks pass.
- `scripts/lib.sh` has `pdm_dotnet` (finds the per user .NET SDK on Windows, or `~/.dotnet` or a system install on Linux).
- `docs/UI.md` (G6): the style guide for the portal and the add-in. Tokens (colors with checked contrast, 4px spacing, one radius, 5 type sizes), Lucide icons, the status table (same icon, color and words in portal and add-in), components, words, keyboard.
- Portal web app (G6) in `portal/web`, live at http://10.10.10.11/. See "Portal web app" below and `portal/web/README.md`.
- Portal API G6 additions: folders, newest releases, shop with made marks, download any version, admin (people, settings, storage, add-in versions). Migration `ShopMarksAndClients` (tables `shop_marks`, `clients_seen`). Turned off accounts lose access. New unit and integration tests: `run-tests.sh` gives 65 of 65 passing.
- `portal/web/run-deploy.sh` and `portal/web/deploy/deploy.sh`: build on the PC, install in the CT, switch with one link.
- `portal/web/e2e/`: Playwright tests (24, all pass) against the deployed portal, `seed.sh` for sample data in `pdm-portal-test`, `run.sh` to run it all. Screenshots in `docs/screenshots/g6`.
- `scripts/test-server.sh` now also checks the web app, deep links and cache headers. All checks pass.
- The 6147 PDM add-in (G7) in `addin/`: `Pdm.Core`, `Pdm.AddIn`, `Pdm.Cli` (pdm.exe), `Pdm.Tests`, with `Build-Addin.ps1`, `Install-Dev.ps1`, `Register-Machine.ps1`, `tools/Get-Tools.ps1` and `login-second-user.sh`. Installed and tested in Luke's SOLIDWORKS. See "Add-in (G7)" below.
- `addin/Pdm.Tests/run-tests.sh`: 58 tests (unit, pane and integration against the real Gitea), all pass. `Test-CadHost.ps1` and `Test-CadVault.ps1` are the SOLIDWORKS tests. The hands-on test is [G8 test in SOLIDWORKS](g8-test.md).
- `docs/UI.md` section 8 (the add-in) and screenshots in `docs/screenshots/g7`.
- `addin/Spike`: the G1 test add-in, with build and register scripts. Kept as a reference (see below).
- `docs/notes/sw-api-facts.md` (SOLIDWORKS API facts with links) and `docs/notes/spike-results.md` (G1 results).

## Server (Vultr)
| Item | Value |
|---|---|
| Host | Vultr VPS `6147-pdm`, Debian 13 (trixie), kernel 6.12.118 |
| CPU, RAM, swap | 1 vCPU, 2 GB, 5.4 GB swap |
| Disks | 55 GB root (`/dev/vda2`). 200 GB volume `/dev/vdb` (ext4, label `pdm-data`) on `/mnt/pdm-data`, bind mounted onto `/var/lib/gitea`, `/var/lib/postgresql`, `/var/lib/pdm-portal` and `/srv/6147-pdm` (fstab, no `nofail`) |
| Network | Public 64.177.15.186, Tailscale 100.126.255.55 |
| DNS | `pdm.tonkabots.site` and `git.tonkabots.site`, A records for 64.177.15.186 in Cloudflare, proxied (orange cloud) |
| Time zone | America/Chicago, chrony keeps the clock |
| Login | Tailscale SSH only: `ssh pdmadmin@100.126.255.55` (sudo without password) or root. OpenSSH is off. If Tailscale is down, use the Vultr console. |
| Firewall | nftables table `inet pdm` (only this table is replaced, so Tailscale's rules stay). Inbound policy drop. Allows loopback, established, ping, all on `tailscale0`, TCP 80 and 443 from Cloudflare's ranges only, UDP 41641 (Tailscale direct). ufw was removed. Rules in `/etc/nftables.conf`, written by `base.sh`. |
| fail2ban | `pdm-gitea` jail (Gitea log in the journal, filter from the Gitea docs). 10 failures in 10 minutes bans the IP for 30 minutes as a Cloudflare IP Access Rule. Tailscale addresses are never banned. The sshd jail is off. |
| Updates | unattended-upgrades, daily, Debian security archive only |

## Git server (G3)
| Item | Value |
|---|---|
| Gitea | 28.4.0, binary at `/usr/local/bin/gitea-28.4.0` (link `/usr/local/bin/gitea`), SHA256 and GPG signature checked at install. systemd `gitea.service`, user `git`. Listens on 127.0.0.1:3001 only. |
| Gitea files | Config `/etc/gitea/app.ini` (made from `server/gitea/app.ini.template`, root:git 640). Data `/var/lib/gitea`, repos `/var/lib/gitea/data/gitea-repositories`, LFS `/var/lib/gitea/lfs`. Logs: `journalctl -u gitea`. |
| Gitea settings | LFS on, no file size limit, locks on. Offline mode. No sign up, login needed for every page and the API. SSH off (HTTP only). Server hooks allowed for admins. Webhooks only to 127.0.0.1:5080 (`[security] EGRESS_MODE=strict`, `ALLOWED_HOST_LIST`). OAuth2 provider on. |
| PostgreSQL | 17.12 (Debian `postgresql-17` 17.12-0+deb13u1), 127.0.0.1:5432 only. Databases `gitea`, `portal` and `portal_test` (tests only), each owned by its own user. Tuning in `/etc/postgresql/17/main/conf.d/pdm.conf`: shared_buffers 1 GB, effective_cache_size 4 GB, work_mem 16 MB, maintenance_work_mem 256 MB, max_connections 100. |
| Caddy | 2.11.9 from the official Caddy apt repo (key `65760C51EDEA2017CEA2CA15155B6D79CA56EA34`), held with `apt-mark hold`. `/etc/caddy/Caddyfile` from `server/gitea/Caddyfile.template`. Port 3000 to Gitea with no body limit and no read or write timeouts. Port 80: `/api/*` to the portal API (body limit `PORTAL_MAX_SHOP_FILE_MB`, no buffering for live events); everything else is the web app from `PORTAL_WEB_DIR/current` (`try_files` to `index.html`, `index.html` not cached, `/assets` cached a year, nosniff, DENY framing, same-origin referrer). HTTP only. |
| Gitea accounts | `pdm-admin` (site admin, in Owners and Admins). `pdm-bot` (restricted, read only on the vault, its token is used by the hook). `pdm-portal` (site admin, the portal's service account; token scopes write:admin, write:organization, write:repository, write:user). `pdm-test-a` and `pdm-test-b` (restricted, only on the test repos; in the test teams `PortalTestTeam` and `PortalTestAdmins`). `pdm-e2e` (Test Student, in Team, used by the Playwright tests). The three test accounts are blocked except while a test runs. |
| Org and repos | Org `frc6147` (private). Teams `Team` (write on code and releases, all repos) and `Admins` (admin, all repos). Repo `frc6147/vault`: private, seeded in G4, default branch `main`, protected (push on, force push off, cannot be deleted), wiki, issues, pull requests, projects, packages and actions off. Repo `frc6147/pdm-lock-test` is made again by every lock test, `frc6147/pdm-seed-test` by every vault seed test, `frc6147/pdm-portal-test` by the portal tests and `test-server.sh` (all have the hook except the one the integration tests make). |
| Vault | Seeded in G4 by `vault-seed/push-seed.sh` as `pdm-admin` (first layout `0e993c4`), then moved to the per year layout by `migrate-per-year.sh` (`39915c0`, `652f5d4`). G10 added six templates. G11 added the shared library and kickoff folders. |
| Lock test | Gitea alone accepts pushes that change files someone else has locked. git-lfs on a PC only warns unless `locksverify` is on. With the hook every such push is refused. Details: `docs/notes/lock-test.md`. |
| LFS speed from Luke's PC | 50 MB up in 21.0 s (2.4 MB/s), down in 5.5 s (9.1 MB/s), over Tailscale. Likely the home connection, not the server. |
| Secret names added | `GITEA_DB_PASSWORD` (replaces `POSTGRES_PASSWORD`, which is no longer used), `GITEA_SECRET_KEY`, `GITEA_INTERNAL_TOKEN`, `GITEA_LFS_JWT_SECRET`, `GITEA_OAUTH2_JWT_SECRET`, `GITEA_BOT_TOKEN`, `GITEA_TEST_A_PASSWORD`, `GITEA_TEST_B_PASSWORD`. Filled: those plus `GITEA_ADMIN_PASSWORD`, `GITEA_ADMIN_TOKEN`, `PORTAL_DB_PASSWORD`. G5 added and filled: `PORTAL_GITEA_TOKEN`, `PORTAL_OAUTH_CLIENT_SECRET`, `WEBHOOK_SECRET`, `HOOK_SHARED_SECRET`, `PORTAL_TEST_DB_PASSWORD`. G6 added and filled: `PORTAL_E2E_PASSWORD`. None are empty. |

## Portal API (G5)
| Item | Value |
|---|---|
| Service | `pdm-portal.service`, user `pdm-portal`, 127.0.0.1:5080 only, behind Caddy at http://10.10.10.11/api. Self-contained linux-x64 build (no .NET installed in the CT). Release folders `/opt/pdm-portal/releases/<time>-<commit>`, link `current`. Config `/etc/pdm-portal/portal.env` (root:pdm-portal 640, holds secrets). Data `/var/lib/pdm-portal`. |
| Database | `portal`, made by EF Core migrations (first: `Initial`). Tables: commits, files (with a `tsvector` search column and GIN index), file_versions, file_references, repo_settings, number_counters, number_reservations, locks, releases, shop_files, blobs, activity, index_state. |
| Sign in | Gitea OAuth2. App "6147 Portal" (confidential, redirect http://10.10.10.11/api/auth/callback, client id `f9879c68-c30f-4425-9fa8-8be57ebf0d79`) for the web, with PKCE S256 and a 12 hour cookie. App "6147 PDM add-in" (public, redirect `http://127.0.0.1/callback` on any port, client id `755c4aff-ff14-4077-a317-afda969bd7e3`) for the add-in, which sends the Gitea token as Bearer. Gitea shows an "Allow" page once per person and app, then skips it. Team or Admins membership is checked through the Gitea API, cached 5 minutes. |
| Indexer | Webhook on push (signed with `WEBHOOK_SECRET`), plus a full check every 5 minutes and at start. Indexes the vault and `pdm-portal-test`. The vault is indexed: 5 commits, settings read (subsystems RB, DT, IN). Rebuild from scratch tested on the server (`portal/reindex.sh`). |
| Locks | Mirrored from Gitea every 30 s, after each index run, and on `POST /api/locks/refresh`. Admins break them through the API (force unlock as `pdm-portal`), logged in the activity feed. |
| Releases | Revision letters from settings (A to Y without I, O, Q, S, X, Z, then AA). Annotated tag `release/<number>/<rev>` made by `pdm-portal`. Revise sets the file to Revising; only the reviser can check it in, with `-o pdm-revise=<number>`; the next indexed change puts it back to work in progress. |
| Uploads | Previews `preview.png` and `preview.glb` by LFS oid, max 50 MB. Shop files per release (pdf, dxf, dwg, step, stp, stl, 3mf, zip), max 200 MB. |
| Live events | `GET /api/events`, Server-Sent Events: lock, push, release, revise, number, and a ping every 25 s. |
| Speed | A live check-in was indexed through the webhook in under 1 second. 50 parallel number requests over the SSH tunnel all got different numbers. |

## Portal web app (G6)
| Item | Value |
|---|---|
| Address | http://10.10.10.11/ (sign in with your Gitea account) |
| Files in the CT | `/opt/pdm-portal-web/releases/<time>-<commit>`, link `current`, served by Caddy. Newest 5 kept. |
| Pages | Home, Search, File (3D preview with orbit, fit and section; picture fallback; data card; history with download of any version; where used; BOM with Process, Vendor, Material and CSV export; releases with shop files), Browse, Shop (by Process, made boxes), Who has what (admins break check outs), New number, Deleted, Admin (people, season and subsystems, storage and test data, add-in versions) |
| Look | Dark by default, light mode switch. Tonkabots yellow `#FFD105` as the one accent, warm greys, Inter and JetBrains Mono served by the portal. Logo in the top bar. |
| Live | Listens to `/api/events`; lists reload by themselves. A note shows if the connection drops. |
| Speed | Measured by the tests over Tailscale (about 140 ms round trip to hera): every page ready in about 0.37 s. three.js (159 KB gzip) loads only for a 3D preview. |
| Test data | `portal/web/e2e/seed.sh` fills `pdm-portal-test`. Admin, Storage and test data, Show data from switches a browser to it (a note shows on every page). |
| Unit tests | 20 Vitest tests (time words, CSV, API client, components) |
| Browser tests | 24 Playwright tests on desktop Chrome and a Pixel 7: sign in through Gitea, search with the keyboard, 3D view with fit and section, downloads, BOM CSV, browse, shop made boxes, who has what, break a check out, new number, add, reset, turn off and on a person, settings check-in, storage, deleted, 404, theme, phone menu, 44 px tap targets, no sideways scroll, every page under 1 s |

Screenshots (`docs/screenshots/g6`): [home dark](screenshots/g6/home-dark.png), [home light](screenshots/g6/home-light.png), [file 3D](screenshots/g6/file-preview-dark.png), [file 3D light](screenshots/g6/file-preview-light.png), [BOM](screenshots/g6/file-bom-dark.png), [BOM light](screenshots/g6/file-bom-light.png), [history](screenshots/g6/file-history-dark.png), [browse](screenshots/g6/browse-dark.png), [shop](screenshots/g6/shop-dark.png), [shop light](screenshots/g6/shop-light.png), [who has what](screenshots/g6/checkouts-dark.png), [break dialog](screenshots/g6/break-dialog-dark.png), [new number](screenshots/g6/numbers-dark.png), [deleted](screenshots/g6/deleted-dark.png), [admin people](screenshots/g6/admin-people-dark.png), [admin storage](screenshots/g6/admin-storage-dark.png), [phone home](screenshots/g6/phone-home-dark.png), [phone shop](screenshots/g6/phone-shop-dark.png), [phone menu](screenshots/g6/phone-menu-dark.png).

## Add-in (G7)
| Item | Value |
|---|---|
| Version | 0.9.3 (`ADDIN_VERSION` in config), COM class `{193F0D89-BCA1-413B-8797-5BE55E1FB0FD}`, ProgId `Frc6147.Pdm` |
| On Luke's PC | Portal installer uses `%LOCALAPPDATA%\6147 PDM\app`. The earlier HKLM key made by `Register-Machine.ps1` also works with this installer. Vault at `C:\6147 Vault`. |
| Second person | pdm.exe profile `second` signed in as `pdm-e2e`, clone at `%USERPROFILE%\6147 Vault Second` |
| Bundled tools | MinGit 2.56.1 (64-bit) and git-lfs 3.8.1 (windows-amd64), SHA256 in config. The PC's own Git and Git config are never used |
| Clone settings | `lfs.fetchinclude` from the folder picker, `lfs.concurrenttransfers` 4 (`LFS_CONCURRENT_TRANSFERS`), `lfs.transfer.maxretries` 20 (`LFS_MAX_RETRIES`), fetchrecent 0 days, `lfs.pruneoffsetdays` 0, `locksverify` on, `core.longpaths`, `core.autocrlf false`, credential helper `pdm.exe --profile <name> credential`, read-only fix after the clone |
| Sign in | Gitea OAuth2 public client, loopback on a free port, PKCE. Access token 1 hour (renewed by itself), refresh token 730 hours (Gitea default), stored in Windows Credential Manager |
| Status | git status, server changes since the last Get latest, LFS locks (cached for offline), portal released and revising states, live events from `/api/events` (refresh within about 1.5 s of a lock or push) |
| Previews | PNG and GLB made at check in (a file not open is shown for a moment, isometric), uploaded by the file's LFS oid read from Git, retried for a day |
| Prune | `git lfs prune` 2 minutes after start when the last one is older than 7 days (`LFS_PRUNE_DAYS`) |
| Logs | `%LOCALAPPDATA%\6147 PDM\logs`, 14 days, tokens scrubbed (tested) |

Tested in Luke's SOLIDWORKS 2026 SP4.1 on 2026-11-23:
- Sign in in the browser, setup with the folder picker, the tree with status icons and details.
- New part, check in: data card filled by the add-in (Number, Description, Designer, Subsystem), meta file valid, read-only after, portal indexed it.
- Editing the read-only part asked "Check out?"; checked out and saved without reopening; check in with PNG and GLB previews on the portal.
- pdm-e2e checked the part out: the tree showed the red lock live; editing showed "pdm-e2e has this checked out".
- pdm-e2e checked in a change; Get latest with the part open reloaded it in place (`swReloadOkay`). Undo check out with the part open reloaded it too.
- FeatureManager right-click shows the four 6147 items. Check out from the pane opens the file.
- A waiting (queued) check in from pdm.exe went through with `pdm send`.
- Test part `6147-27-DT-0001 PDM Test Plate.SLDPRT` removed from the vault afterwards (`aae2ffd`, kept in history). Number 6147-27-DT-0001 stays used.

Found and fixed during the test: the add-in class needs IDispatch for SOLIDWORKS's menu callbacks (`ClassInterfaceType.AutoDispatch`); the SOLIDWORKS interop DLLs ship next to the add-in as in G1; previews are filed by the oid read from Git because SOLIDWORKS holds open files; doubles in meta files are written as decimals (.NET Framework wrote 0.084000000000000005).

G12 verified that a checked-out edit survives a real disconnect and reaches B's copy after reconnecting. It also checked in an assembly with its new child files. The integration suite tested queued check-in. The outside-the-vault and newer SOLIDWORKS warnings passed in G14.

Vault changes in G7: subsystems were RB and EE (an Admin page test on 2026-11-22 removed DT and IN). DT and IN were put back through the portal settings endpoint (`2ee2f4a`); EE stays because it has part numbers. Subsystems now: RB, DT, IN, EE.

## Add-in spike (G1)
- Add-ins load in SOLIDWORKS 2026 SP4.1 Student Edition. Task pane, references, custom properties, PNG and GLB export, and the open, save, modify and close events all work.
- Per user install works except one key: `HKLM\SOFTWARE\SolidWorks\Addins\{CLSID}` needs admin once per PC. Everything else is in HKCU and `%LOCALAPPDATA%\6147 PDM`.
- Editing a read-only file fires ModifyNotify. "Check out?" then making the file writable and calling `SetReadOnlyState(false)` lets the student save without reopening.
- Must carry into G7: the WM_GETDLGCODE keyboard fix for WPF text boxes; GLB export puts underscores in place of spaces in the name; writing a property does not mark the file dirty; returning 1 from FileSaveNotify blocks a save.
- Removed from Luke's PC after testing (keys and test files). Reinstall with `addin/Spike/README.md` if needed.

## Versions
| Thing | Version | Status |
|---|---|---|
| SOLIDWORKS on Luke's PC | 2026 SP4.1 (34.4.1.1011), Student Edition | Interop DLLs 34.4.1.1011 from `api\redist` |
| .NET SDK (add-in and portal build) | 10.0.404 (runtime 10.0.15) | Pinned as `DOTNET_SDK_VERSION` and in `portal/global.json`. Latest .NET 10 SDK and runtime in the official release list on 2026-11-22 (10.0.15 is a security release). .NET 11 is out; the portal stays on .NET 10 as decided |
| Portal NuGet packages | Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4, EFCore.NamingConventions 10.0.1, Microsoft.EntityFrameworkCore.Design 10.0.15, Microsoft.AspNetCore.OpenApi 10.0.15, JsonSchema.Net 9.7.0 | Newest 10.x on NuGet 2026-11-22 |
| Portal test packages | xunit.v3 4.0.3 (Microsoft Testing Platform runner, set in `portal/global.json`), Microsoft.AspNetCore.TestHost 10.0.15, dotnet-ef 10.0.15 (local tool) | Newest 10.x and xunit.v3 on NuGet 2026-11-22 |
| .NET Framework target | 4.8 (x64), runs on CLR 4.0.30319 | PC has 4.8.1. Reference assemblies from NuGet `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3 |
| Gitea | 28.4.0 | Installed in G3. Latest stable on dl.gitea.com and GitHub on 2026-11-22. SHA256 `0b60b8ef...a237` and GPG key `7C9E6815...EC1592E2` pinned in config |
| PostgreSQL | 17.12 | Debian 13 package `postgresql-17` 17.12-0+deb13u1, gets Debian security updates |
| Caddy | 2.11.9 | Latest release on 2026-11-22, official apt repo, held |
| git, git-lfs on Luke's PC | 2.45.1.windows.1, git-lfs 3.5.1 | Used by the lock and LFS tests |
| Debian template | debian-13-standard_13.6-1_amd64.tar.zst | Downloaded to `local` on hera in G2 |
| git-lfs in the add-in | 3.8.1 (2026-10-22), `git-lfs-windows-amd64-v3.8.1.zip` | Pinned as `GIT_LFS_VERSION` and `GIT_LFS_SHA256` (matches the release's `sha256sums.asc`). Latest release on 2026-11-23 |
| MinGit in the add-in | 2.56.1 (Git for Windows 2.56.1.windows.1, 2026-11-10), `MinGit-2.56.1-64-bit.zip` | Pinned as `MINGIT_VERSION` and `MINGIT_SHA256` (matches the release notes and GitHub's digest). Latest release on 2026-11-23 |
| Add-in packages | JsonSchema.Net 9.7.0 (Core), xunit.v3 4.0.3 (tests), Microsoft.NETFramework.ReferenceAssemblies 1.0.3 | Same versions as the portal uses |
| Lucide icons in the add-in | lucide-react 1.77.0 | Same as the portal, made into WPF paths by `make-icons.mjs` |
| Node.js on Luke's PC | 24.22.2 (`NODE_MAJOR=24`), npm 11.19.1 | Builds the web app |
| Web app packages | react and react-dom 19.3.1, react-router 8.5.2, @tanstack/react-query 5.108.3, three 0.187.0, lucide-react 1.77.0, @fontsource-variable/inter 5.3.0, @fontsource/jetbrains-mono 5.3.0 | Newest on npm 2026-11-22, exact versions in `portal/web/package.json` and the lock file |
| Web build and test tools | vite 8.3.8, @vitejs/plugin-react 6.3.0, typescript 7.0.2, vitest 5.1.1, jsdom 31.0.1, @testing-library/react 16.3.3, @playwright/test 1.65.1 (Chromium from `npx playwright install`) | Newest on npm 2026-11-22, peer versions checked |
| ajv-cli | 5.0.0 (ajv 8) | Pinned as `AJV_CLI_VERSION`, run through npx by `vault-seed/test-seed.sh` for the JSON Schema checks |
| JSON Schema | draft 2020-12 | Current version on json-schema.org. JsonSchema.Net 9.7.0 (latest on NuGet 2026-11-13) targets netstandard2.0 and net10.0, so the add-in and portal can share it |
| Proxmox VE on hera | pve-manager 9.2.21, kernel 7.0.14 | Read only check |

## Ports and URLs
| What | Where |
|---|---|
| Portal web app | https://pdm.tonkabots.site/ |
| Portal API | https://pdm.tonkabots.site/api (health /api/health) |
| Add-in update feed and download page | https://pdm.tonkabots.site/updates/ |
| Gitea | https://git.tonkabots.site/ (log in as `pdm-admin`) |
| http | Port 80 sends everything to https (308) and answers Let's Encrypt |
| Gitea itself | 127.0.0.1:3001 on the server |
| Portal API itself | 127.0.0.1:5080 on the server |
| PostgreSQL | 127.0.0.1:5432 on the server |
| Caddy admin | localhost:2019 on the server |
| SSH | Tailscale SSH on 100.126.255.55 only |

## Checklist
- [x] G0 Repo foundation, config and design doc
- [x] G1 Add-in spike: prove it loads in my SOLIDWORKS
- [x] G2 Debian 13 container on hera
- [x] G3 Gitea, PostgreSQL, Caddy and lock enforcement
- [x] G4 Seed the vault repo
- [x] G5 Portal API
- [x] G6 Portal web app
- [x] G7 Add-in core: setup, Get latest, Check out, Check in
- [x] G8 Add-in PDM features
- [x] G9 Installer and auto-update
- [x] G10 Templates, properties and subsystems
- [x] G11 Parts library: COTS, hardware, field and KoP importer ready for kickoff
- [x] G12 Two-person test and fix what breaks
- [x] G13 Guides, roster setup and the admin runbook
- [x] G14 Final review

## Notes for the next prompts
- Webhooks may only go to 127.0.0.1:5080; change `WEBHOOK_ALLOWED_HOSTS` if the portal port changes. The LFS locks list is only on the LFS endpoint (`/<owner>/<repo>.git/info/lfs/locks`), not in `/api/v1`.
- G8: the Deleted page tells students to restore from the 6147 tab: History, Deleted files, Restore. Use those words in the add-in.
- G10: subsystems and the season can now be changed on the Admin page (a check-in to `.pdm/settings.json`). Keep `vault-seed/content` in step.
- G8: release is `POST /api/files/<id>/release {commit, comment}` after the check in (the `pdm-release` push option is not needed); then upload the shop package with `PUT /api/releases/<id>/shop/<name>`. Revise is `POST /api/files/<id>/revise {reason}`, then check in with `-o pdm-revise=<number>`.
- G8 validates settings against the vault schema, checks subsystem folders and field lists, and validates metadata at check in.
- G8: New file reserves part and assembly numbers. Drawings reuse the chosen model's number. The template picker starts with the SOLIDWORKS default for the chosen file type.
- G8: `ICadHost` (Pdm.Core) is the place for new SOLIDWORKS work (rename, release, history). SOLIDWORKS calls must run on its UI thread (`SwHost.On`). The FeatureManager menu items are `PdmAddin.Popups`; menu callbacks need the class to stay `ClassInterfaceType.AutoDispatch`.
- G8 supports ordinary deletion and restoration from the 6147 tab.
- G9: use the portal installer for normal installs. Run the separate machine MSI once per PC. See the runbook for the update certificate and publishing steps.
- To repeat the G12 handoff and offline check, use `addin/Pdm.Tests/Test-CadVault.ps1 -HandsOn` after setting up the test repo and the `second` profile. Add `-WindowsUser PdmRehearsal` to run B under a separate Windows account.
## Later
- [ ] Add the team roster now that the server is public
- [ ] Rehearse a full rebuild of a new server from the backup
- [x] Alerts when a backup fails or the server is down (`server/monitor/`)
- [ ] Second admin set up (RUNBOOK, Second admin)
- [ ] Add official 2027 Field and Kit of Parts CAD after kickoff
- [ ] Season rollover script

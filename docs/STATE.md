# State

Last updated: 2026-11-22, after G4.

## What exists now
- The repo layout, with a one-line README in each folder (see the repo map in `CLAUDE.md`).
- `config/hera.env` (live values), `config/example.env` (same keys, with comments), `config/secret-names.txt`.
- `scripts/lib.sh` and `scripts/Lib.psm1`: load and check config, read and write secrets by name.
- `scripts/check-config.sh` and `scripts/Test-Config.ps1`: config checks, both pass.
- `scripts/Initialize-Secrets.ps1`: adds missing secret names to the secrets file. Run once; the six Git PDM names exist and are empty.
- `docs/DESIGN.md`, this file, `docs/RUNBOOK.md`.
- CT 104 `pdm-git` on hera, running, set up by `infra/hera/create-ct.sh` and `infra/container/run-base.sh`. `infra/container/check.sh` passes, also after a reboot of the CT.
- Git server in CT 104 (G3): PostgreSQL, Gitea and Caddy, set up by `server/gitea/run-setup.sh` and `server/gitea/admin-setup.sh`. See "Git server" below.
- `server/hooks/pre-receive`: refuses pushes that change files checked out by someone else or anything in `Archive/`. Installed in `frc6147/vault` by `server/hooks/install-hook.sh`. Released check is a stub until G5.
- `server/hooks/test-locks.sh` (lock test) and `scripts/test-server.sh` (all server checks). Both pass. Results: `docs/notes/lock-test.md`.
- `scripts/lib.sh` can now write secrets (`pdm_set_secret`, `pdm_ensure_secret`) and run a folder of files in the CT (`pdm_ct_run_dir`). `scripts/gitea-api.sh` has Gitea API, CLI and git helpers.
- `scripts/lib.sh` has `pdm_quote` for sending arguments over SSH.
- The vault `frc6147/vault` is seeded (G4): `.gitattributes`, `.gitignore`, `.pdm/settings.json`, `.pdm/schema/`, and the per year folder layout (`Library/Hardware`, `Library/Electronics`, `2027/Field`, `2027/Robot`, `2027/Offseason`) with a one-line README.txt in each folder. No Templates, Prototypes, Archive, COTS or KoP for now (Luke's choice). README.txt lines have no commas. Format: `docs/vault-format.md`.
- `vault-seed/`: the seed (`content/`), `render.sh` (fills in config values), `push-seed.sh` (adds missing seed files, never overwrites unless you name a file with `--replace`), `migrate-per-year.sh` (moved the vault from the first layout, only README.txt files), `remove-folders.sh` (removes folders that only hold README.txt files), `test-seed.sh` (checks on this PC) and `test-vault.sh` (round trip on the server). Both tests pass. `scripts/test-server.sh` now runs `test-vault.sh` too.
- `scripts/Install-DotnetSdk.ps1`: installs the pinned .NET SDK per user (no admin) into `%LOCALAPPDATA%\Microsoft\dotnet`. Done on Luke's PC.
- `addin/Spike`: the G1 test add-in, with build and register scripts. Kept as a reference (see below).
- `docs/notes/sw-api-facts.md` (SOLIDWORKS API facts with links) and `docs/notes/spike-results.md` (G1 results).

## Container (CT 104)
| Item | Value |
|---|---|
| Id, hostname | 104, `pdm-git` (id 147 was dropped: ids are cluster wide, zeus has 101 to 103) |
| OS | Debian 13.8 (from template `debian-13-standard_13.6-1_amd64.tar.zst`, then full-upgrade) |
| Type | Unprivileged, nesting on, starts when hera boots |
| CPU, RAM, swap | 4 cores, 8192 MB, 2048 MB |
| Disk | 200 GB on `local` (raw file `local:104/vm-104-disk-0.raw`) |
| Network | `vmbr1`, 10.10.10.11/24, gateway 10.10.10.1, DNS 1.1.1.1 and 9.9.9.9 |
| Time zone | America/Chicago |
| Login | `ssh pdmadmin@10.10.10.11` with your `id_ed25519` key. sudo without password. Root login and passwords are off. |
| Firewall | nftables, inbound policy drop. Open: loopback, established, ping, and TCP 22, 80, 3000 from 10.10.10.0/24 only. Rules in `/etc/nftables.conf`, written by `base.sh`. |
| fail2ban | sshd jail, systemd backend, nftables bans. 10.10.10.1 (hera) is never banned, because all Tailscale traffic arrives from it. |
| Updates | unattended-upgrades, daily, Debian security archive only |
| Time | chrony runs with `-x` (watch only). An unprivileged CT cannot set the clock; it uses hera's clock. |
| SSH service | `ssh.service`; the template's `ssh.socket` is turned off (both on broke reloads) |

Package versions in the CT: openssh-server 1:10.0p1-7+deb13u4, git 1:2.47.3-0+deb13u1, git-lfs 3.6.1-1+deb13u1, nftables 1.1.3-1, fail2ban 1.1.0-8, chrony 4.6.1-3+deb13u2, unattended-upgrades 2.12, jq 1.7.1-6+deb13u4, curl 8.14.1-2+deb13u7.

## Git server (G3)
| Item | Value |
|---|---|
| Gitea | 28.4.0, binary at `/usr/local/bin/gitea-28.4.0` (link `/usr/local/bin/gitea`), SHA256 and GPG signature checked at install. systemd `gitea.service`, user `git`. Listens on 127.0.0.1:3001 only. |
| Gitea files | Config `/etc/gitea/app.ini` (made from `server/gitea/app.ini.template`, root:git 640). Data `/var/lib/gitea`, repos `/var/lib/gitea/data/gitea-repositories`, LFS `/var/lib/gitea/lfs`. Logs: `journalctl -u gitea`. |
| Gitea settings | LFS on, no file size limit, locks on. Offline mode. No sign up, login needed for every page and the API. SSH off (HTTP only). Server hooks allowed for admins. Webhooks only to 127.0.0.1:5080 (`[security] EGRESS_MODE=strict`, `ALLOWED_HOST_LIST`). OAuth2 provider on. |
| PostgreSQL | 17.12 (Debian `postgresql-17` 17.12-0+deb13u1), 127.0.0.1:5432 only. Databases `gitea` and `portal`, each owned by its own user. Tuning in `/etc/postgresql/17/main/conf.d/pdm.conf`: shared_buffers 1 GB, effective_cache_size 4 GB, work_mem 16 MB, maintenance_work_mem 256 MB, max_connections 100. |
| Caddy | 2.11.9 from the official Caddy apt repo (key `65760C51EDEA2017CEA2CA15155B6D79CA56EA34`), held with `apt-mark hold`. `/etc/caddy/Caddyfile` from `server/gitea/Caddyfile.template`. Port 3000 to Gitea with no body limit and no read or write timeouts. Port 80 answers 503 "not set up yet" until G5. HTTP only. |
| Gitea accounts | `pdm-admin` (site admin, in Owners and Admins). `pdm-bot` (restricted, read only on the vault, its token is used by the hook). `pdm-test-a` and `pdm-test-b` (restricted, only on `pdm-lock-test`). |
| Org and repos | Org `frc6147` (private). Teams `Team` (write on code and releases, all repos) and `Admins` (admin, all repos). Repo `frc6147/vault`: private, seeded in G4, default branch `main`, protected (push on, force push off, cannot be deleted), wiki, issues, pull requests, projects, packages and actions off. Repo `frc6147/pdm-lock-test` is made again by every lock test, `frc6147/pdm-seed-test` by every vault seed test (both have the hook). |
| Vault | Seeded in G4 by `vault-seed/push-seed.sh` as `pdm-admin` (first layout `0e993c4`), then moved to the per year layout by `migrate-per-year.sh` (`39915c0`, `652f5d4`). COTS and KoP removed and text rewritten (`77a37c6`, `5e64de4`). 17 files, no CAD yet. |
| Lock test | Gitea alone accepts pushes that change files someone else has locked. git-lfs on a PC only warns unless `locksverify` is on. With the hook every such push is refused. Details: `docs/notes/lock-test.md`. |
| LFS speed from Luke's PC | 50 MB up in 21.0 s (2.4 MB/s), down in 5.5 s (9.1 MB/s), over Tailscale. Likely the home connection, not the server. |
| Secret names added | `GITEA_DB_PASSWORD` (replaces `POSTGRES_PASSWORD`, which is no longer used), `GITEA_SECRET_KEY`, `GITEA_INTERNAL_TOKEN`, `GITEA_LFS_JWT_SECRET`, `GITEA_OAUTH2_JWT_SECRET`, `GITEA_BOT_TOKEN`, `GITEA_TEST_A_PASSWORD`, `GITEA_TEST_B_PASSWORD`. Filled: those plus `GITEA_ADMIN_PASSWORD`, `GITEA_ADMIN_TOKEN`, `PORTAL_DB_PASSWORD`. Still empty: `PORTAL_OAUTH_CLIENT_SECRET`, `HOOK_SHARED_SECRET` (G5). |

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
| .NET SDK (add-in build) | 10.0.404 | Pinned as `DOTNET_SDK_VERSION`. Latest SDK in the official .NET 10 release list on 2026-11-22 |
| .NET Framework target | 4.8 (x64), runs on CLR 4.0.30319 | PC has 4.8.1. Reference assemblies from NuGet `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3 |
| Gitea | 28.4.0 | Installed in G3. Latest stable on dl.gitea.com and GitHub on 2026-11-22. SHA256 `0b60b8ef...a237` and GPG key `7C9E6815...EC1592E2` pinned in config |
| PostgreSQL | 17.12 | Debian 13 package `postgresql-17` 17.12-0+deb13u1, gets Debian security updates |
| Caddy | 2.11.9 | Latest release on 2026-11-22, official apt repo, held |
| git, git-lfs on Luke's PC | 2.45.1.windows.1, git-lfs 3.5.1 | Used by the lock and LFS tests |
| Debian template | debian-13-standard_13.6-1_amd64.tar.zst | Downloaded to `local` on hera in G2 |
| git-lfs, latest | 3.8.1 (2026-10-22) | Not installed anywhere yet. G7 bundles a pinned git-lfs; 3.8 uses `core.ignoreCase`, the `.gitattributes` patterns cover both cases anyway |
| ajv-cli | 5.0.0 (ajv 8) | Pinned as `AJV_CLI_VERSION`, run through npx by `vault-seed/test-seed.sh` for the JSON Schema checks |
| JSON Schema | draft 2020-12 | Current version on json-schema.org. JsonSchema.Net 9.7.0 (latest on NuGet 2026-11-13) targets netstandard2.0 and net10.0, so the add-in and portal can share it |
| Proxmox VE on hera | pve-manager 9.2.21, kernel 7.0.14 | Read only check |

## Ports and URLs
SSH, Gitea and the port 80 placeholder are live. The portal and update feed come in G5 and G9.

| What | Where |
|---|---|
| SSH to the container | 10.10.10.11:22 |
| Gitea (through Caddy), live | http://10.10.10.11:3000/ (log in as `pdm-admin`) |
| Gitea itself, live | 127.0.0.1:3001 in the container |
| Portal web and API (through Caddy) | http://10.10.10.11/ and /api (answers 503 until G5) |
| Portal API itself | 127.0.0.1:5080 in the container |
| Add-in update feed | http://10.10.10.11/updates/ |
| PostgreSQL, live | 127.0.0.1:5432 in the container |

## hera facts (2026-11-22)
- Storage `local` has about 417 GB free. `nvme2` is 97.7% full (VM 100), not used.
- Before G2: 64 GB RAM (about 42 GB free), 12 threads, load about 0.15.
- hera is in a Proxmox cluster with node zeus. Guest ids are shared: 100 and 6147 on hera, 101 to 103 on zeus (on zeus's own 192.168.1.0/24). All are in `PVE_PROTECTED_VMIDS`.
- VM 100 "services" (10.10.10.10) running, VM 6147 "pdm-6147" stopped.
- hera NATs 10.10.10.0/24 out through vmbr0, and Tailscale traffic to vmbr1 arrives from 10.10.10.1.
- Your `known_hosts` had an old key for 10.10.10.11 from some earlier machine. `create-ct.sh` replaced it with the CT's real key, read through hera.

## Checklist
- [x] G0 Repo foundation, config and design doc
- [x] G1 Add-in spike: prove it loads in my SOLIDWORKS
- [x] G2 Debian 13 container on hera
- [x] G3 Gitea, PostgreSQL, Caddy and lock enforcement
- [x] G4 Seed the vault repo
- [ ] G5 Portal API
- [ ] G6 Portal web app
- [ ] G7 Add-in core: setup, Get latest, Check out, Check in
- [ ] G8 Add-in PDM features
- [ ] G9 Installer and auto-update
- [ ] G10 Templates, properties and subsystems
- [ ] G11 Parts library: COTS, hardware, field and KoP
- [ ] G12 Two-person test and fix what breaks
- [ ] G13 Guides, roster and the admin runbook
- [ ] G14 Final review

## Notes for the next prompts
- G5: finish the released check in `server/hooks/pre-receive` (`PORTAL_HOOK_URL`, `HOOK_SHARED_SECRET`), then rerun `install-hook.sh vault`. Webhooks may only go to 127.0.0.1:5080; change `WEBHOOK_ALLOWED_HOSTS` if the portal port changes. The LFS locks list is only on the LFS endpoint (`/<owner>/<repo>.git/info/lfs/locks`), not in `/api/v1`.
- G7: the add-in must set `lfs.<url>.locksverify=true` in each clone (git-lfs only warns without it).
- G7: after the setup clone, run `git lfs post-checkout <40 zeros> HEAD 1` once. Without it a new clone's lockable files stay writable (git-lfs only fixes files that changed between two commits). Plain `git clone` on Luke's PC only got it right because of the global hooks folder `~/.githooks`. Also check that Undo check out and Roll back (`git restore`) leave files read-only.
- G5 and G7: validate `.pdm/settings.json` and meta files with the schemas in `.pdm/schema/` (draft 2020-12, JsonSchema.Net), plus the cross checks listed in `docs/vault-format.md`.
- G10: subsystems (RB, DT, IN, folders under `2027/Robot/`), properties and lists in `.pdm/settings.json` are placeholders. Change them in the vault with a normal check in (`push-seed.sh` never overwrites), and in `vault-seed/content` so a rebuild matches. Templates need a folder again: add it to `vault-seed/content` and run `push-seed.sh`.

## Later
- [ ] Team access from the internet (Tailscale sharing, Cloudflare Tunnel with Access, or a reverse proxy with TLS)
- [ ] Backups (Gitea dump, pg_dump, vzdump of CT 104, restic offsite, a restore test)
- [ ] Delete VM 6147, then grow CT 104 to 300 GB
- [ ] Season rollover script

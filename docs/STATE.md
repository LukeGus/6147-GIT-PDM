# State

Last updated: 2026-11-22, after G1 and G2.

## What exists now
- The repo layout, with a one-line README in each folder (see the repo map in `CLAUDE.md`).
- `config/hera.env` (live values), `config/example.env` (same keys, with comments), `config/secret-names.txt`.
- `scripts/lib.sh` and `scripts/Lib.psm1`: load and check config, read and write secrets by name.
- `scripts/check-config.sh` and `scripts/Test-Config.ps1`: config checks, both pass.
- `scripts/Initialize-Secrets.ps1`: adds missing secret names to the secrets file. Run once; the six Git PDM names exist and are empty.
- `docs/DESIGN.md`, this file, `docs/RUNBOOK.md`.
- CT 104 `pdm-git` on hera, running, set up by `infra/hera/create-ct.sh` and `infra/container/run-base.sh`. `infra/container/check.sh` passes, also after a reboot of the CT. No Gitea yet (G3).
- `scripts/lib.sh` has `pdm_quote` for sending arguments over SSH.
- `scripts/Install-DotnetSdk.ps1`: installs the pinned .NET SDK per user (no admin) into `%LOCALAPPDATA%\Microsoft\dotnet`. Done on Luke's PC.
- `addin/Spike`: the G1 test add-in, with build and register scripts. Installed on Luke's PC and loads in SOLIDWORKS (see below).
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

## Add-in spike (G1)
- Add-ins load in SOLIDWORKS 2026 SP4.1 Student Edition. Task pane, references, custom properties, PNG and GLB export, and the open, save, modify and close events all work.
- Per user install works except one key: `HKLM\SOFTWARE\SolidWorks\Addins\{CLSID}` needs admin once per PC. Everything else is in HKCU and `%LOCALAPPDATA%\6147 PDM`.
- Editing a read-only file fires ModifyNotify. "Check out?" then making the file writable and calling `SetReadOnlyState(false)` lets the student save without reopening.
- Must carry into G7: the WM_GETDLGCODE keyboard fix for WPF text boxes; GLB export puts underscores in place of spaces in the name; writing a property does not mark the file dirty; returning 1 from FileSaveNotify blocks a save.
- On Luke's PC now: spike CLSID `{4EA4D9BA-9AFC-4B50-9488-557FB3F9B2AD}` registered (COM in HKCU, add-in key in HKLM), files in `%LOCALAPPDATA%\6147 PDM\Spike`. It loads every time SOLIDWORKS starts until removed. Test files in `Documents\6147 Spike Test`.

## Versions
| Thing | Version | Status |
|---|---|---|
| SOLIDWORKS on Luke's PC | 2026 SP4.1 (34.4.1.1011), Student Edition | Interop DLLs 34.4.1.1011 from `api\redist` |
| .NET SDK (add-in build) | 10.0.404 | Pinned as `DOTNET_SDK_VERSION`. Latest SDK in the official .NET 10 release list on 2026-11-22 |
| .NET Framework target | 4.8 (x64), runs on CLR 4.0.30319 | PC has 4.8.1. Reference assemblies from NuGet `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3 |
| Gitea | 28.4.0 | Pinned in config. Latest stable on 2026-11-22 (Gitea moved from 1.27.x to 28.x numbering). Recheck in G3. |
| Debian template | debian-13-standard_13.6-1_amd64.tar.zst | Downloaded to `local` on hera in G2 |
| Proxmox VE on hera | pve-manager 9.2.21, kernel 7.0.14 | Read only check |

## Ports and URLs
SSH is live. The rest is planned for G3 and later.

| What | Where |
|---|---|
| SSH to the container | 10.10.10.11:22 |
| Gitea (through Caddy) | http://10.10.10.11:3000/ |
| Gitea itself | 127.0.0.1:3001 in the container |
| Portal web and API (through Caddy) | http://10.10.10.11/ and /api |
| Portal API itself | 127.0.0.1:5080 in the container |
| Add-in update feed | http://10.10.10.11/updates/ |
| PostgreSQL | 127.0.0.1:5432 in the container |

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
- [ ] G3 Gitea, PostgreSQL, Caddy and lock enforcement
- [ ] G4 Seed the vault repo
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

## Later
- [ ] Team access from the internet (Tailscale sharing, Cloudflare Tunnel with Access, or a reverse proxy with TLS)
- [ ] Backups (Gitea dump, pg_dump, vzdump of CT 104, restic offsite, a restore test)
- [ ] Delete VM 6147, then grow CT 104 to 300 GB
- [ ] Season rollover script

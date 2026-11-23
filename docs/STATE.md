# State

Last updated: 2026-11-22, after G0.

## What exists now
- The repo layout, with a one-line README in each folder (see the repo map in `CLAUDE.md`).
- `config/hera.env` (live values), `config/example.env` (same keys, with comments), `config/secret-names.txt`.
- `scripts/lib.sh` and `scripts/Lib.psm1`: load and check config, read and write secrets by name.
- `scripts/check-config.sh` and `scripts/Test-Config.ps1`: config checks, both pass.
- `scripts/Initialize-Secrets.ps1`: adds missing secret names to the secrets file. Run once; the six Git PDM names exist and are empty.
- `docs/DESIGN.md`, this file, `docs/RUNBOOK.md`.
- No server yet. CT 147 does not exist.

## Versions
| Thing | Version | Status |
|---|---|---|
| Gitea | 28.4.0 | Pinned in config. Latest stable on 2026-11-22 (Gitea moved from 1.27.x to 28.x numbering). Recheck in G3. |
| Debian template | debian-13-standard_13.6-1_amd64.tar.zst | Listed by `pveam available` on hera |
| Proxmox VE on hera | pve-manager 9.2.21, kernel 7.0.14 | Read only check |

## Ports and URLs (planned)
| What | Where |
|---|---|
| SSH to the container | 10.10.10.47:22 |
| Gitea (through Caddy) | http://10.10.10.47:3000/ |
| Gitea itself | 127.0.0.1:3001 in the container |
| Portal web and API (through Caddy) | http://10.10.10.47/ and /api |
| Portal API itself | 127.0.0.1:5080 in the container |
| Add-in update feed | http://10.10.10.47/updates/ |
| PostgreSQL | 127.0.0.1:5432 in the container |

## hera facts (2026-11-22)
- Storage `local` has about 417 GB free. `nvme2` is 97.7% full (VM 100), not used.
- VM 100 "services" running, VM 6147 "pdm-6147" stopped. CT 147 and 10.10.10.47 not checked yet (G2 does that).

## Checklist
- [x] G0 Repo foundation, config and design doc
- [ ] G1 Add-in spike: prove it loads in my SOLIDWORKS
- [ ] G2 Debian 13 container on hera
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
- [ ] Backups (Gitea dump, pg_dump, vzdump of CT 147, restic offsite, a restore test)
- [ ] Delete VM 6147, then grow CT 147 to 300 GB
- [ ] Season rollover script

# 6147 PDM: rules for every session

Read `docs/DESIGN.md` (how it works) and `docs/STATE.md` (what exists, what is next) before doing anything.
The prompts G0 to G14 live on the plan page in `plan/index.html`.

## Who and what
- FRC Team 6147, about 15 students and mentors, new to SOLIDWORKS (coming from Fusion 360). Luke (a student) runs this. Explain things in plain words.
- SOLIDWORKS 2026 SP4.1, Student and Education serials, personal laptops and school PCs (maybe no admin rights).
- No SOLIDWORKS PDM license, so this is a PDM built on Git and Git LFS.
- Server: Gitea + PostgreSQL + 6147 portal (ASP.NET Core on .NET 10, React, three.js) + Caddy on one Debian 13 Vultr VPS (`6147-pdm`, 1 vCPU, 2 GB RAM, live data on a 200 GB volume). Public at https://pdm.tonkabots.site/ and https://git.tonkabots.site/.
- Client: a SOLIDWORKS add-in (C#, .NET Framework 4.8) that hides Git from students.

## Hard limits
- The PDM no longer runs on hera. Do not touch hera, zeus or any VM or CT on them.
- Only ports 80 and 443 are open to the internet. Admin access (SSH) is Tailscale only. Ask before opening anything else. Cloudflare goes in front later.
- Free only. Ask before anything that costs money. No backups unless Luke asks.
- Decisions in DESIGN.md are made. Do not reopen them.

## Rules
- No em dash or en dash anywhere: code, comments, docs, UI text, commits.
- Comments short and only when needed. UI text and docs in short, simple words a new student understands.
- UI follows `docs/UI.md` (written in G6): no gradients, glows, glass, emoji, decorative blobs or hero sections. Plain surfaces, one accent color, one icon set, consistent spacing.
- Secrets never go in the repo, a commit, a log or a reply. Generate strong passwords, store them with `Set-PdmSecret`, refer to them by name, and remind Luke to copy them to his password manager.
- Every server change is a script in this repo that is safe to run again (bash for the server, PowerShell for Windows). No manual changes. The server must be rebuildable from the repo.
- Check current official docs before choosing versions, flags, ports or APIs (Gitea, git-lfs, Caddy, help.solidworks.com, Microsoft Learn). Pin exact versions. List what you checked in the final message.
- Need something only Luke can give? Ask with AskUserQuestion, say what and why, then keep going.
- Do not stop at phases or milestones. Work until the prompt is done.
- Found a bug outside the prompt's scope? Ask Luke whether to fix it.
- Done means a check proves it: a service answers, a test passes, a real file round trip works, SOLIDWORKS shows the result.

## Definition of done
Code and scripts committed, tests passing, `docs/STATE.md` updated (what exists, versions, ports, URLs, what is left, no secrets), `docs/RUNBOOK.md` updated where admin steps changed.
Commits: short conventional messages (`feat:`, `fix:`, `chore:`, `docs:`), 100 chars max, Luke's normal git identity, no Co-Authored-By, session or "Generated with" lines. Push to `main`.
End the reply with "What you need to do": numbered steps only Luke can do, in order, saying what each unblocks.

## Config
- All environment values live in `config/vultr.env` (IPs, disk, versions, ports, URLs, names, paths). Nothing is hard-coded in scripts or code.
- `config/example.env` has the same keys with comments. Add a new key to both files.
- Format is plain `KEY=value` lines, no shell code, no comments after a value, so bash and PowerShell read it the same way.
- Another server (for example a school server) only needs a new `config/<name>.env`, picked with `PDM_CONFIG=config/<name>.env`.
- Bash: `source scripts/lib.sh; pdm_load_config; pdm_require CT_ID CT_IP`
- PowerShell: `Import-Module scripts\Lib.psm1; Import-PdmConfig | Out-Null; Get-PdmConfig CT_IP`
- Check it: `bash scripts/check-config.sh` or `powershell -File scripts\Test-Config.ps1`

## Secrets
- File: `C:\Users\Luke\.6147-pdm\secrets.env` (`SECRETS_FILE` in config, override with `PDM_SECRETS_FILE`). Plain `NAME=value` lines.
- Names the scripts need are listed in `config/secret-names.txt`. `scripts/Initialize-Secrets.ps1` adds any missing ones (empty) and never changes existing lines.
- Read: `pdm_secret NAME` (bash) or `Get-PdmSecret NAME` (PowerShell). Write: `Set-PdmSecret NAME value`. Never print the result.
- Never `cat` or `Get-Content` the secrets file.

## Repo map
| Path | What |
|---|---|
| `plan/` | The plan page with prompts G0 to G14 |
| `config/` | `vultr.env`, `example.env`, `secret-names.txt` |
| `scripts/` | `lib.sh`, `Lib.psm1`, config check, admin scripts |
| `infra/container/` | Server base setup: data disk, firewall, admin user (`run-base.sh`, `check.sh`) |
| `server/gitea/` | Gitea, PostgreSQL and Caddy setup |
| `server/hooks/` | The vault's pre-receive hook |
| `portal/api/` | Portal API, ASP.NET Core on .NET 10 |
| `portal/web/` | Portal web app, React, Vite, three.js |
| `addin/` | Pdm.Core, Pdm.AddIn, Pdm.Cli, Pdm.Tests, Installer |
| `vault-seed/` | Starting content for `frc6147/vault` |
| `docs/` | DESIGN, STATE, RUNBOOK, later UI and guides |

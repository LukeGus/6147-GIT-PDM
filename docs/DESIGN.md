# 6147 PDM design

How the 6147 PDM works and why. Values like IPs, ports and names come from `config/vultr.env`; the ones shown here are the Vultr values.

## 1. The idea

We have no SOLIDWORKS PDM license, so we build the same thing on Git and Git LFS.

| PDM idea | Here |
|---|---|
| Vault | One Git repo, `frc6147/vault`, cloned to `C:\6147 Vault` on every PC |
| File versions | Git commits. Big CAD files are stored by Git LFS on the server |
| Check out | Take the file's LFS lock. The file becomes writable for you only |
| Check in | Commit with a comment, push, release the lock |
| Get latest | Pull, then reload anything open in SOLIDWORKS |
| Data card | SOLIDWORKS custom properties, plus a small JSON meta file per CAD file |
| Workflow | Work in progress, Released (rev A, B, C). Work goes on after a release, and the next release replaces it. Tracked by the portal |

Students never see Git. The add-in does all of it.
Why: Git LFS has file locking built in, which is the same idea as PDM check out, and Gitea gives us a free server with LFS and locks.

## 2. The pieces

| Piece | What it is | Why |
|---|---|---|
| Config | `config/vultr.env` holds every value: IPs, data disk, versions, ports, URLs. All scripts read it through `scripts/lib.sh` or `scripts/Lib.psm1`. | Moving to another server only needs a new config file and `scripts/migrate-server.sh`. |
| Secrets | `C:\Users\Luke\.6147-pdm\secrets.env` on the admin PC, read by name. | Passwords never go in the repo. |
| Server | Vultr VPS `6147-pdm`: Debian 13, 1 vCPU, 2 GB RAM, 55 GB root disk, plus a 200 GB volume that holds all live data (bind mounted onto the Gitea, PostgreSQL, portal and feed folders). Public IP 64.177.15.186. Both sites go through the Cloudflare proxy, and the firewall takes TCP 80 and 443 from Cloudflare only. Admin SSH is Tailscale SSH only, OpenSSH is off. fail2ban watches Gitea sign ins and bans at Cloudflare. Unattended security updates. Nightly encrypted backups to Cloudflare R2. | Moved off hera on 2026-11-29 so the team can reach it from anywhere. One small box is easy to rebuild from scripts. Data on the volume can move to a new VPS. |
| Gitea | Pinned version (`GITEA_VERSION`). Org `frc6147`, repo `vault`, teams Team and Admins. LFS and LFS locks on. No open registration, no anonymous access. `main` is protected: no force push, no deletion. | Free, light, has LFS locks, an OAuth2 provider and a good API. |
| PostgreSQL | Debian package, local only. Databases `gitea` and `portal`, each with its own user. | One database server for both, already in Debian. |
| Pre-receive hook | Installed into the vault repo by script. Refuses pushes that change files locked by someone else or anything in `Archive`. Reads locks with the read only `pdm-bot` account and asks the portal about files in the older revise state. | The LFS lock spec leaves enforcement to the server. The hook makes locks mandatory even for plain Git. |
| Portal API | ASP.NET Core on .NET 10, EF Core, PostgreSQL. Hands out part numbers, indexes each push (Gitea webhook) from the meta files, stores previews and shop files by LFS oid, tracks release state, mirrors locks, sends live events (Server-Sent Events). | Gitea does not know about part numbers, properties, BOMs or releases. |
| Portal web | React, Vite, TypeScript, three.js. Search, file pages (data card, history, where used, BOM, downloads), 3D viewer, Shop, Who has what, Activity, Admin. | One place for the whole team, including people without SOLIDWORKS open. |
| Caddy | HTTPS with Let's Encrypt certificates for `git.tonkabots.site` (Gitea on 127.0.0.1:3001) and `pdm.tonkabots.site` (web app, `/api` to 127.0.0.1:5080, `/updates/` for the download page and add-in feed). http goes to https. HSTS. Large bodies and long timeouts for LFS. | One front door. Gitea and the API only listen on localhost. A public certificate means no certificate setup on PCs. |
| Add-in | .NET Framework 4.8 COM add-in with a WPF task pane (the 6147 tab). `Pdm.Core` (netstandard2.0) holds all logic, shared with `pdm.exe` (Pdm.Cli) and the tests. Ships its own MinGit and git-lfs. Token in Windows Credential Manager. Installs per user, updates itself. One HKLM key per PC needs admin once (G1). | SOLIDWORKS loads .NET Framework add-ins. Bundled Git means nothing else to install on school PCs. |
| Vault on PCs | A Git clone at `C:\6147 Vault`, or `%USERPROFILE%\6147 Vault` if C:\ is not writable. LFS downloads all folders unless the user excludes them in Downloads. | SOLIDWORKS saves full reference paths, so every PC uses the same path. |

Logins: local Gitea accounts made by a script. The portal and add-in sign in through Gitea OAuth2 (PKCE), so each person has one password.
Why: no outside identity provider, nothing to pay for, works offline from the internet.

Access now: the portal and Gitea are on the internet at https://pdm.tonkabots.site/ and https://git.tonkabots.site/, behind the Cloudflare proxy and a Gitea sign in (no sign up, no anonymous pages, passwords at least 12 characters). No Cloudflare Access: it cannot do git and the add-in, and every student would sign in twice. Admin SSH is Tailscale only.

## 3. Vault layout

```
C:\6147 Vault                 (repo frc6147/vault)
  .gitattributes              CAD types: LFS + lockable, any letter case
  .gitignore                  SOLIDWORKS temp files
  .pdm\
    settings.json             subsystems, numbering, properties, required fields
    schema\                   JSON Schemas for settings and meta files
    meta\                     one small JSON per CAD file, same folder tree as the vault
  00 Templates\               approved SOLIDWORKS templates and materials
  Library\                    parts every season can use, one folder per category
    Electronics\              Motors, Motor controllers, Sensors, Power and control
    Motion\                   Gearboxes, Swerve, Wheels, Sprockets and chain, Pulleys and belts, Gears, Bearings, Shafts and hubs
    Structure\                Tube and channel, Brackets and gussets
    Hardware\                 Screws, Nuts and washers, Rivets, Standoffs and spacers, Shaft collars, Bearings
    Other\                    anything else
  2027\                       one folder per season
    Field\                    the game field and field elements
    KoP\                      Kit of Parts models when imported
    Robot\
      Main Assembly\          top-level robot assembly
      Drivetrain\
      Intake\
      ...                     one folder per subsystem (codes set in G10)
    Offseason\                offseason projects after that season
```

The approved template files live under `00 Templates/`. The add-in checks them against the template release tag. The portal and add-in use the same library list from the API (`/api/library`). Purchased CAD lives in the category folders. Parts from before the categories sit straight in `Library/Electronics/` and `Library/Hardware/`, and the API picks their category from the name. The portal and add-in show the actual vault folder names. The server hook treats `Archive/` as read-only if it is ever added.

The full format of `.gitattributes`, `.pdm/settings.json`, the schemas and meta files is in `docs/vault-format.md`.

Why one repo: references between the library and the season folders stay inside one clone, and LFS keeps each PC small because only picked folders and current versions download.

### .gitattributes
Every CAD and export type is LFS, binary and lockable, matched in any letter case, for example `*.[sS][lL][dD][pP][rR][tT] filter=lfs diff=lfs merge=lfs -text lockable`. Types: sldprt, sldasm, slddrw, slddrt, drwdot, prtdot, asmdot, sldmat, sldbomtbt, sldlfp, step, stp, iges, igs, x_t, x_b, stl, 3mf, dxf, dwg, pdf, png, jpg, glb, zip. `.pdm/**/*.json` stays normal text.
Why: CAD files cannot be merged, so two people must never edit the same file. `lockable` makes Git LFS keep them read-only until you hold the lock. Windows file names are not case sensitive but Git patterns are, so patterns cover both cases.

### .pdm/settings.json
Read by the add-in and the portal. Holds:
- `schemaVersion`, `team`, `season`
- `subsystems`: code, name, folder (for example `DT`, `Drivetrain`, `2027/Robot/Drivetrain`)
- `numbering`: format (`{team}-{yy}-{sub}-{seq4}`), assembly rule (ends in 00)
- `properties`: name, type (text, list, number), list values, configuration level or file level, required at check-in, required at release
- `lists`: Process (set by admins on the Admin page, now 3D print and Machined) and Material. The material choices come from the team material list (`.pdm/materials.json`)
- `revisions`: scheme (A, B, C, skipping I, O, Q, S, X, Z)
- `swVersion`: the team's SOLIDWORKS major version, so the add-in can warn about newer saves

Why in the repo: every PC gets the same rules with Get latest, and history shows who changed them.

### .pdm/meta files
One JSON per CAD file at `.pdm/meta/<vault path>.json`, for example `.pdm/meta/2027/Robot/Drivetrain/6147-27-DT-0104 Bracket.SLDPRT.json`. Written by the add-in at every check-in. Holds:
- `schemaVersion`, `path`, `number`, `kind` (part, assembly, drawing)
- `swVersion` the file was saved in
- `properties` (file level) and `configurations` (name plus its properties)
- `references`: path and configuration of each child, with quantity for assemblies; the model for drawings
- `mass`, `material` when known

Why: the portal builds search, where used and BOM for any commit from plain text in Git, without opening CAD files and without a Document Manager key. Small text files also merge cleanly when two people push close together.

## 4. Check in, step by step

1. Find the file's references and add any new files they need (for example a new part inside your assembly).
2. Fill routine data-card fields from the file name and subsystem rules. Validate the card without prompting. Ask for manufacturing details at release.
3. Save, write `.pdm/meta/<file>.json`, render PNG and GLB previews in the background.
4. Commit with the comment, then rebase on the newest `main`. Locked files cannot conflict, and text files merge.
5. Push. The server hook checks locks, releases and Archive. Then release the lock, unless "keep checked out" was picked.
6. Upload previews to the portal. The portal indexes the commit and tells every other add-in to refresh.

Why rebase: history stays a straight line, which makes history and rollback simple for students.

## 5. Workflow

| State | Means | Who moves it |
|---|---|---|
| Work in progress | Being designed. Anyone can check it out. | Starts here |
| Released | Ready to make. The model and its saved drawings with the same number share a revision, a Git tag and a shop package. The tag keeps that exact version. People can keep checking out and checking in the file. | Anyone on the team, with a comment |
| Release again | The next letter (rev B) is tagged from the newest check in and replaces rev A in Done. Rev A stays in history. | Anyone on the team, with a comment |

Why anyone can release: the team is small and builds fast. The comment and the Git tag keep a record.

Why work goes on after a release: the build team can make rev A while design keeps improving the part. Nobody has to stop and revise first. The shop always sees the newest release only.

Files revised with the older Revise action keep its rules until they are checked in or released again.

## 6. Part numbers

Format `6147-27-DT-0104`: team, last two digits of the season, subsystem code, four digit sequence.
- The portal hands them out (`POST /api/numbers`) with a row lock per season and subsystem, so two people never get the same number.
- Assemblies get the next free number ending in 00 (0100, 0200, ...). Parts fill in after it.
- A number is reserved to the person who asked. If no file uses it after 7 days, it goes back.
- File name is `NUMBER Name`, for example `6147-27-DT-0104 Bracket.SLDPRT`. Drawings take the model's number.
- Library parts use the LB series. Field and Kit of Parts models use the FK series.

Why: a number on every part is what the shop, the BOM and the build team talk in.

## 7. Lock enforcement

Three layers:
1. On the PC: lockable files are read-only until checked out. Editing one in SOLIDWORKS asks "Check out?"
2. In the add-in: check in only includes files you hold the lock for, plus new files.
3. On the server: the pre-receive hook refuses a push that changes a file locked by someone else, a file in the older revise state (unless the push carries the revise option from the person who revised it), or anything under `Archive/`. Messages are plain, for example "Bracket.SLDPRT is checked out by Cayden. Ask Cayden to check it in first."

Why the hook: the Git LFS lock spec leaves enforcement to the server. G3 tested it (`docs/notes/lock-test.md`): Gitea alone accepts a push that changes a file someone else has locked, and git-lfs on the PC only warns unless `locksverify` is on. With the hook every such push is refused, even from plain Git. Only the admin account may change `Archive/`, with the push option `pdm-archive`.

## 8. Permissions

| Action | Team | Admins |
|---|---|---|
| Get latest, check out, check in | yes | yes |
| New part numbers | yes | yes |
| Release (with a comment) | yes | yes |
| Delete a file (it stays in history) | yes | yes |
| Break someone else's lock | no | yes |
| Remove a Deleted record from the portal | no | yes |
| Add and disable people, change settings | no | yes |

Admins are Luke and one mentor.
Why: students can do all daily work alone; only actions that can lose someone's work need an admin.

## 9. If something goes wrong

| Event | What limits the damage | What you do |
|---|---|---|
| Someone breaks a part | Every check-in is kept | Roll back from History in the add-in |
| Someone deletes a folder | The CAD files and cards are removed in one check-in | In the 6147 tab, open History, then Deleted files. Pick a file and restore all CAD files from the same deletion. |
| A file is left checked out | Admins can break locks | Ask them to check in, or break the lock in the portal. Their local edits stay on their PC. A waiting check-in needs recovery if it used the broken check out. |
| A push is rejected | The hook says why in plain words | The add-in shows the message and how to fix it |
| Container breaks | Everything is rebuilt by scripts | Rebuild from the repo, then restore the nightly backup from R2 |

Backups: restic sends an encrypted backup to Cloudflare R2 every night (repos, LFS, database dumps, portal files, feed). It keeps 31 days of nightly backups and 12 monthly ones. An R2 bucket lock keeps backup data for 30 days, so a break in on the server cannot delete it. A restore test runs every month. Clones on PCs only hold recent versions, so they are not a backup.

## 10. Other decisions

| Decision | Why |
|---|---|
| One vault path on every PC (`C:\6147 Vault`, profile folder fallback) | SOLIDWORKS saves full reference paths. |
| Rename and move only through the add-in | It renames through the SOLIDWORKS API so parents update, then moves the file in Git. |
| Warn on newer SOLIDWORKS versions | Files saved in a newer major version cannot open in an older one. |
| No Toolbox | Use the shared parts in `Library/Hardware`. |
| No Document Manager key | Properties, references and previews come from the add-in at check-in. |
| GLB previews | SOLIDWORKS saves glTF and GLB (Extended Reality export), so the portal shows real 3D in the browser. |
| Portal activity feed only | No Discord, fewer moving parts. |
| Add-in installs per user | School PCs may not give admin rights. G1 showed files, the COM class and the startup switch can all be per user. SOLIDWORKS only reads its add-in list from `HKLM\SOFTWARE\SolidWorks\Addins`, so that one key (no path in it, never changes) is a one time admin step per PC. See `docs/notes/spike-results.md`. |

We build a few common fasteners as simple SOLIDWORKS parts. Each has one name and one vault number, so every PC opens the same file. SOLIDWORKS Toolbox can create fastener files or configurations on each PC, which makes references depend on that PC's Toolbox setup. Our models use the outside sizes and simple holes. Check the real fastener before you design a tight fit.

## 11. Git mapping

What each PDM action runs. `<p>` is a vault path, `<c>` a commit. The add-in runs these through `Pdm.Core` with the bundled Git and git-lfs.

| PDM action | Git and LFS commands |
|---|---|
| Setup (first time) | `GIT_LFS_SKIP_SMUDGE=1 git clone <GITEA_URL>frc6147/vault.git "C:\6147 Vault"`; `git lfs install --local`; `git config lfs.fetchinclude "Library,2027/Robot/Drivetrain"`; `git config lfs.concurrenttransfers 4`; `git config lfs.transfer.maxretries 20`; `git config lfs.fetchrecentrefsdays 0`; `git config lfs.<GITEA_URL>frc6147/vault.git/info/lfs.locksverify true`; `git config credential.helper "<addin>\pdm.exe credential"`; `git lfs post-checkout 0000000000000000000000000000000000000000 HEAD 1` (makes lockable files read-only, see below); `git lfs pull` |
| Pick folders | `git config lfs.fetchinclude "<folders>"`; `git lfs pull`. Files outside stay as small pointer files, shown as "not downloaded". |
| Download one file on demand | `git lfs pull --include "<p>"` |
| Get latest | `git fetch origin`; `git merge --ff-only origin/main` when nothing is waiting to check in, else `git rebase origin/main`; `git lfs pull` |
| Status | `git status --porcelain=v2`; `git lfs locks --verify --json` (ours and theirs); `git diff --name-only HEAD origin/main` (out of date) |
| Check out | `git lfs locks --path "<p>" --json` (is it free?); `git lfs lock "<p>"`. LFS makes the file writable. |
| Check in | `git add -- <p> <new files> <meta files>`; `git commit -m "<comment>"`; `git fetch origin`; `git rebase origin/main`; `git push origin main`; `git lfs unlock "<p>"` (skipped for "keep checked out") |
| Undo check out | `git restore --source=HEAD --staged --worktree -- "<p>"`; `git lfs unlock "<p>"` |
| Break lock (admin) | `git lfs unlock --force --id <lock id>`, or the same through the portal, which calls Gitea |
| History | `git log --follow --format="%H%x09%an%x09%aI%x09%s" -- "<p>"` |
| Open an old version | `git show <c>:"<p>" \| git lfs smudge -- "<p>" > <temp file>` (and the same for its references at that commit) |
| Roll back | Check out, then `git restore --source=<c> -- "<p>"`, then a normal check in |
| New file | Saved by the add-in, then part of the next check in (`git add`). Lockable files are writable when new. |
| Rename or move | Check out the file and its parents; rename through the SOLIDWORKS API; `git mv "<old meta>" "<new meta>"`; `git add -A -- "<old>" "<new>"`; check in together; `git lfs unlock --id <lock id>` for the old path |
| Delete | Check out; `git rm -- "<p>" "<meta>"`; check in; `git lfs unlock --id <lock id>` |
| Restore deleted | `git log --diff-filter=D --format=%H -1 -- "<p>"` gives `<c>`; `git restore --source=<c>^ -- "<p>" "<meta>"`; check in |
| Release | Check in the model and its same-number drawings together. `POST /api/files/<id>/release` records them and creates one annotated tag `release/<number>/<rev>` through the Gitea API. |
| Revise (older files only) | `POST /api/files/<id>/revise` with a reason, then the next check in uses `git push -o pdm-revise=<number> origin main`. The add-in no longer offers it. |
| Who has what | `git lfs locks --json`, or the portal's mirror of Gitea's LFS locks |
| Free disk space | `git lfs prune` (on a schedule) |
| Website check out | `POST <repo>.git/info/lfs/locks {path}` with the person's token |
| Website check in | LFS batch upload as the person; in the portal's bare clone: `read-tree <main>`, `hash-object -w` for pointers and meta files, `update-index --cacheinfo`, `write-tree`, `commit-tree -p <main>`; `git push -o pdm-client=web -o pdm-lock=<id> origin <commit>:refs/heads/main` as the person; `POST .../locks/<id>/unlock` |
| Server side check | pre-receive hook (`hooks/pre-receive.d/pdm`) reads old and new refs from stdin, lists the paths each new commit changes with `git diff-tree`, checks locks (Gitea LFS locks endpoint `/<owner>/<repo>.git/info/lfs/locks`), files being revised (portal) and `Archive/`. The pusher is `GITEA_PUSHER_NAME`; push options are in `GIT_PUSH_OPTION_*` |

git-lfs only makes lockable files read-only when they change between two commits, so a new clone's first checkout leaves them writable. The `post-checkout` call in Setup fixes that once; after it, `git lfs pull`, Get latest, lock and unlock keep them right (G4, `vault-seed/test-vault.sh`).

Push options reach the hook (confirmed in G3 with `pdm-archive`). Annotated tags through `POST /repos/{owner}/{repo}/tags` with a message, and force unlock through the LFS locks endpoint as a site admin, are confirmed in G5.

## 12. Working from the website

Some PCs cannot install the add-in (school PCs need an admin for the one HKLM key). Every daily job also works in the portal, and the add-in keeps working the same way.

| Job | On the website |
|---|---|
| Check out, undo | The portal takes or drops the LFS lock with the person's own Gitea token, so the lock is theirs. |
| Download to edit | A part downloads as is. An assembly or drawing downloads as a zip with every file it uses, in vault folders, so SOLIDWORKS finds them after unzipping. |
| Check in | The student drops the saved files (or a Pack and Go zip). The portal checks the name, the content and that it changed, uploads the files to Git LFS as the student, writes the meta files, and pushes one commit as the student. |
| Data card | **Edit data card** on a file page saves the card at once, no check out needed (unless someone else has the file). The card is Name, Material and Process. Material comes from the team material list, and the weight is worked out from the model volume SOLIDWORKS saved and the material's density. Anyone can type a weight instead (for example from a scale), which wins until it is set back to the material. For assemblies the student keeps the parts list. The add-in copies a website card, the SOLIDWORKS material and a typed weight into the file at its next check out. |
| New file | Pick part or assembly, subsystem and name. The portal gets the number and downloads the team's empty file already named `<number> <name>`. A file dropped on Check in without a number gets one too. |
| Release | The portal stamps the revision on the cards and makes the release. Shop files (STEP, STL, DXF, PDF) are optional and can be added later. Made can be ticked either way. |
| Roll back, restore, copy | Made on the server from files already in Git LFS. Copy works for parts, assemblies (same parts, new number) and drawings. |
| Rename or move | Works for any file. The cards of files that use it point to the new place, so where used and the BOM stay right. SOLIDWORKS asks once for the new place when those files are next opened. The add-in's Rename or move also fixes the paths inside the files. |

Why the person's own token: the lock, the push and the hook checks then belong to the student, exactly as with the add-in. The web sign in asks for the same scopes as the add-in, and the portal keeps the tokens encrypted.

Why git plumbing and not the Gitea file API: the hook needs push options (`pdm-client=web`, `pdm-lock=<id>`), and the file API cannot send them.

## 13. Later (not in G0 to G14)

1. Cloudflare proxy: done. Files are limited to 95 MB because Cloudflare stops uploads over 100 MB. No Cloudflare Access (Luke's choice).
2. Backups: done (nightly to Cloudflare R2, see section 9).
3. Season rollover: a script starts the next season folder (Field, Robot, Offseason) and its number counters. Old seasons stay where they are.

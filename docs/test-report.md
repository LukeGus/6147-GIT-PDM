# G12 test report

Completed November 24, 2026. The checks used the private G12 repo on CT 104 and SOLIDWORKS 2026 SP4.1 on Luke's PC. The add-in build was 0.9.5 with MinGit 2.56.1 and Git LFS 3.8.1. Three pings to the container ranged from 139 to 143 ms and averaged 141 ms. A and B used separate Gitea logins, vault clones and SOLIDWORKS processes under one Windows login. The installed add-in loaded in Luke's normal SOLIDWORKS session.

| Check | Result | Evidence |
|---|---|---|
| Assembly, card and preview | Automatic checks passed | SOLIDWORKS saved a drivetrain assembly with three new parts and two REV library parts. The portal indexed seven valid cards and showed saved previews for the new files. B's clean clone downloaded matching, read-only CAD and opened all five references in SOLIDWORKS from that clone. |
| Lock and update | Passed | B owned the lock. A's edit triggered the read-only dialog naming B and left the saved bytes unchanged. The server rejected A's plain Git push with B named in the reply. After B checked in, Get latest updated the part in A's open assembly from 6 mm to 9 mm. |
| Rename and move | Automatic checks passed | The first run picked the production copy of a same-named library part. The add-in now looks for known references inside the active vault. A moved a part to a different folder and checked in its assembly and drawing. B updated and reopened the assembly with all five references in its own clone. |
| Release and revise | Automatic checks passed | The model and drawing were protected by the same release at A and B. Plain Git changes to either path were refused. Retrying an interrupted upload completed the same A release. The A title block and PDF showed A, and the Shop page listed revision B and served a PDF showing B and the matching part number. The PDF, STEP and STL hashes matched at A. |
| Offline | Passed | A checked out the part and disconnected Tailscale. The private portal stopped answering. A saved a 12 mm edit in SOLIDWORKS, reconnected and checked in. B downloaded matching bytes and opened the 12 mm part in SOLIDWORKS. The add-in integration suite also passed the queued check-in test. |
| Recovery | Automatic checks passed | Live SOLIDWORKS rollback added a history version. The pane restored a deleted part, then deleted and restored a two-file folder with its cards. The add-in suite refused to overwrite a local file on restore. The portal suite verified that only an Admin can break another person's lock. |
| Speed | Measured the small and large assemblies | The small assembly and its associated files took 35.17 s to check in with previews uploaded inline and 24.60 s after moving preview uploads to the background. Its fresh clone took 7.53 s and opened in 1.69 s. The 48,531,847-byte assembly took 97.80 s to check in during a concurrent push, including 14.01 s for B's check-in and 66.3 s in A's Git push. A fresh clone took 15.62 s and matched the author's SHA256. SOLIDWORKS opened and resolved all 17 embedded parts in 3.02 s. Tailscale showed a direct connection at 136 to 139 ms. |
| Concurrent work and names | Automatic checks passed | The portal suite issued 50 distinct numbers in parallel. B pushed while A's large assembly was open. The add-in released SOLIDWORKS's file handle for the rebase and then reloaded the assembly, so both commits survived. The add-in now uses Git's actual path spelling when SOLIDWORKS reports a mixed-case extension in uppercase. |
| Cleanup | Passed | Removed the G12 repo and its portal records. The Windows work folders and shared rehearsal copy went to the Recycle Bin. The team vault and shared portal test branch kept their commits. Used test numbers stay reserved. |

The final runs passed all 60 add-in tests, 74 portal API tests, 20 web unit tests and 10 server hook checks. The standalone SOLIDWORKS check passed. The browser run passed both sign-ins and the Shop PDF check.

## Steps for another run

1. A makes the subsystem assembly with three numbered parts and two library parts, then checks in. B gets latest, opens the assembly, and checks each part, its card and its portal preview.
2. B checks out a part. A tries to edit it and records the name on the read-only message. B changes the shape and checks in. A gets latest with the assembly open and checks the part changed.
3. A uses **Rename or move** to move a used part to a different folder. Both users reopen the assembly and check its references. Use a name with spaces and mixed case.
4. A releases the model and its drawing at A, revises both, then releases at B. Compare the drawing title block and the Shop PDF at both revisions.
5. A checks out a different part. Turn off Tailscale, confirm the portal does not load, edit and save the part, then turn Tailscale back on and check it in. B gets latest and checks the change.
6. Check in a broken part, then roll it back in **History**. Delete a folder and restore its files together from **Deleted files**. Leave a test lock on and use an Admin account to break it after the Team account has tried.

## G14 evidence by gate

| Gate | Evidence |
|---|---|
| G0 | Both config checks cover the common keys and secret names. The config loaders, repo layout, state checklist and Git mappings are in the repo. |
| G1 | [Spike results](notes/spike-results.md) record task pane load, events, references, properties, image and GLB export, read-only behavior, and the HKLM discovery requirement. |
| G2 | `infra/hera/create-ct.sh` and `infra/container/run-base.sh` provision the private container. `infra/container/check.sh` checks key-only SSH, packages, services, and the firewall from inside and outside the subnet. |
| G3 | `server/gitea` installs the pinned services and manages the private vault and protected branch. [Lock test](notes/lock-test.md) records results with and without the hook. `scripts/test-server.sh` checks both release and lock protection and the 50 MB LFS round trip. |
| G4 | `vault-seed/test-seed.sh` checks the layout, schemas, metadata and 25 case-insensitive CAD rules. `vault-seed/test-vault.sh` checks a fresh clone and locked file permissions. [Vault format](vault-format.md) records the file layouts. |
| G5 | `portal/api.Tests` checks the OAuth and team access rules, concurrent part numbers, push indexing and rebuild, locks, releases, previews, shop files, search, BOM, history and live events. `scripts/test-server.sh` checks both OAuth clients and a real indexed check-in. |
| G6 | [UI guide](UI.md), `portal/web/src/pages`, web unit tests, and Playwright checks cover the student and admin pages, the viewer, desktop and phone layouts, and page timings. |
| G7 | `addin/Pdm.Tests` and the G12 results above cover bundled Git tools, setup, status, check in, check out, Get latest, rebase and offline work. The outside-vault and newer-version messages passed in SOLIDWORKS in G14. |
| G8 | [G8 checks](g8-test.md) and `Test-CadVault.ps1` cover cards, new files, rename, history, BOM, release, copy, library insertion, delete, restore and notifications. Library click-to-insert and drag-to-insert both passed. |
| G9 | [State](STATE.md#installer-and-updates-g9) records the real install, update, uninstall, reinstall and standard account test. `scripts/release-addin.ps1` builds the per-user installer and the machine registration MSI. |
| G10 | The seed contains six approved SOLIDWORKS template files. [State](STATE.md#templates-properties-and-subsystems-g10) records the IPS part, linked title block and BOM, and the matching shop downloads at revision A. |
| G11 | [CAD sources](notes/library-sources.md), `Update-Library.ps1`, and `Test-Library.ps1` cover the catalog, starter hardware, approved CAD sources, cleanup and the fresh assembly round trip. The official season files are due at kickoff. |
| G12 | The table above records each completed workflow and its timing. The separate Windows login rehearsal passed in G14. |
| G13 | [Team guide](guide/TEAM-GUIDE.md), [cheat sheet](guide/CHEAT-SHEET.md), [admin guide](guide/ADMIN-GUIDE.md), and [runbook](RUNBOOK.md) cover student setup and admin tasks. [State](STATE.md#guides-and-roster-setup-g13) records the published guide and the roster deferral. |

## G14 test results

| Check | Result |
|---|---|
| Bash and PowerShell config checks | Both passed. The spare setup also used the shared config loader with an alternate address and separate secrets. |
| Vault seed | Passed the schemas, template bytes, folder layout, and Git LFS rules for all 25 types in mixed case. |
| Portal API | 74 passed, zero skipped. The full refreshed run took 8 minutes 27 seconds and used a disposable test repo. The integration suite also proved the API spec rejects anonymous users and users outside the team. |
| Add-in | 60 passed, zero skipped. The real CAD host check also passed in SOLIDWORKS 2026 SP4.1. |
| Web | Type check passed. All 20 unit tests passed. |
| Playwright | 24 passed. The separate G12 Shop scenario needs a rehearsal release number and was skipped. The seven timed pages were ready in 355 to 373 ms. The speed check now picks the exact legacy Library folder because the vault also has 01 Library. |
| Library | A second Gitea user cloned the assembly. SOLIDWORKS resolved all three references from that clone. |
| Add-in download | The installer from the private HTTPS 0.9.5 feed matched the published SHA256. The installed version loaded and kept all four vault file locations and the reference search settings. |
| Live container firewall | Passed key-only SSH, service checks, and the firewall check. Connections from outside the private subnet were dropped and the drop counter went up. |
| Live `scripts/test-server.sh` | **All checks passed.** The services answered, both OAuth sign-ins worked, the firewall and signed hook checks passed, and the vault index had no error. The test check-in appeared in the portal in 2 seconds. The hook denied edits to a released file and all ten lock and Archive checks passed. The 50 MB LFS upload took 59.7 seconds. The download took 5.7 seconds and matched SHA256. |
| CT 105 rebuild | Both builds used the pinned template, their own config and secrets, and the repo scripts. After reboot, both passed the container and server checks, including the index and a 50 MB LFS upload and download with matching SHA256. Uploads took 59.2 and 66.4 seconds. Downloads took 5.6 and 5.3 seconds. The script removed CT 105 after each pass. |
| Minimum add-in version | The hook refused missing, old and malformed versions and an unauthorized maintenance push. It accepted 0.9.5. |
| Token scopes | The hook token can read repos. The portal token can do the repo, team, account, and OAuth setup work it needs. The setup token now uses `write:admin`, `write:organization`, `write:repository`, and `read:user`. Gitea lists one setup token with those scopes. |
| Secret history | Gitleaks 8.30.1 found zero leaks across all available project and vault refs and the staged changes. The review also checked secret file permissions on Windows and in CT 104. |
| Separate Windows login | Passed. B ran under a temporary standard Windows account. All 17 checks passed: lock dialog, assembly reload, and the offline edit round trip with a real Tailscale disconnect. A repeat run after the cleanup fix left no temp folder or SOLIDWORKS process behind. |
| SOLIDWORKS hands-on | Passed. Drag to insert from the library, the outside-vault warning, and the newer SOLIDWORKS version message. |
| Final cleanup | The temporary Windows account, test files and rehearsal repo were removed. The portal was redeployed with normal settings and `scripts/test-server.sh` passed all checks again. |

### Startup fixes from the rebuild

- Proxmox printed disk setup messages on the same stream as the container host key. The create script now keeps those messages separate and checks the key before saving it.
- Caddy could start before the private address was assigned. Its service now retries if startup fails.
- The portal could try to index before Gitea was listening. Its service now waits for a successful Gitea health check.

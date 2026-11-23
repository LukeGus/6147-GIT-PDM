# Lock test (G3)

Question: if Cayden has a file checked out (LFS lock), does Gitea refuse a push from someone else that changes it?
Run on 2026-11-22 with Gitea 28.4.0 on the server and git 2.45.1 with git-lfs 3.5.1 on Luke's PC.
Script: `server/hooks/test-locks.sh` (`--no-hook` and `--hook`). It makes `frc6147/pdm-lock-test` fresh each run.

## Answer
- **Gitea alone does not stop it.** Every push in the first run went through, including plain Git, a rename of the locked file and changes in Archive.
- **git-lfs on the PC only warns by default.** It printed "Unable to push locked files" and then pushed anyway, because `lfs.<url>.locksverify` is not set. The add-in (G7) must set `lfs.<GITEA_URL>frc6147/vault.git/info/lfs.locksverify=true` so the PC stops these pushes early with a clear message.
- **The PDM hook stops all of them.** Second run: every bad push was refused with a plain message. Normal work (unlocked files, your own locked file) still goes through.
- Gitea passes push options to hooks (`GIT_PUSH_OPTION_*`), and gives the pusher name in `GITEA_PUSHER_NAME`.

## Run 1: without the hook

```
1. pdm-test-b changes Bracket.SLDPRT (checked out by pdm-test-a), normal push
  -> ACCEPTED
     | Locking support detected on remote "origin". Consider enabling it with:
     |   $ git config lfs.http://10.10.10.11:3000/frc6147/pdm-lock-test.git/info/lfs.locksverify true
     | Unable to push locked files:
2. pdm-test-b changes Bracket.SLDPRT with the PC lock check off (lfs.locksverify=false)
  -> ACCEPTED
3. pdm-test-b changes Bracket.SLDPRT with plain Git (git push --no-verify)
  -> ACCEPTED
4. pdm-test-b renames Bracket.SLDPRT (checked out by pdm-test-a)
  -> ACCEPTED
5. pdm-test-b changes Archive/old.txt
  -> ACCEPTED
6. pdm-test-b adds Archive/new.txt
  -> ACCEPTED
7. pdm-admin changes Archive/old.txt without the pdm-archive option
  -> ACCEPTED
8. pdm-test-b changes Free.SLDPRT (nobody has it checked out)
  -> ACCEPTED
9. pdm-test-a changes Bracket.SLDPRT (A has it checked out)
  -> STOPPED ON PC
10. pdm-admin changes Archive/old.txt with -o pdm-archive
  -> ACCEPTED

Answer: Gitea on its own does NOT stop a push that changes a file someone else has checked out.
```
Test 9 failed only because test 4 had already renamed Bracket.SLDPRT on the server, so A's copy was out of date. It shows how much damage one missed lock does.

## Run 2: with the hook

```
1. pdm-test-b changes Bracket.SLDPRT (checked out by pdm-test-a), normal push
  -> REJECTED BY SERVER
     | remote: Your check-in was stopped. Nothing was changed on the server.
     | remote:   Bracket.SLDPRT is checked out by pdm-test-a. Ask pdm-test-a to check it in first.
     | remote: Your changes are still on your computer.
OK    locked file, normal push: REJECTED BY SERVER
2. pdm-test-b changes Bracket.SLDPRT with the PC lock check off (lfs.locksverify=false)
OK    locked file, PC lock check off: REJECTED BY SERVER
3. pdm-test-b changes Bracket.SLDPRT with plain Git (git push --no-verify)
OK    locked file, plain git: REJECTED BY SERVER
4. pdm-test-b renames Bracket.SLDPRT (checked out by pdm-test-a)
OK    rename of a locked file: REJECTED BY SERVER
5. pdm-test-b changes Archive/old.txt
     | remote:   Archive/old.txt is in the Archive folder. Archive is read-only.
OK    change in Archive: REJECTED BY SERVER
6. pdm-test-b adds Archive/new.txt
OK    new file in Archive: REJECTED BY SERVER
7. pdm-admin changes Archive/old.txt without the pdm-archive option
OK    admin change in Archive without option: REJECTED BY SERVER
8. pdm-test-b changes Free.SLDPRT (nobody has it checked out)
OK    unlocked file: ACCEPTED
9. pdm-test-a changes Bracket.SLDPRT (A has it checked out)
OK    own locked file: ACCEPTED
10. pdm-admin changes Archive/old.txt with -o pdm-archive
OK    admin change in Archive with option: ACCEPTED

All lock checks passed
```
(Messages shortened after test 1 and 5; each refused push shows the same three lines.)

## How the hook works
- Installed as `hooks/pre-receive.d/pdm` in the repo, next to Gitea's own `gitea` hook. Gitea's `pre-receive` runs every file in that folder.
- Lists the paths changed by each new commit (`git diff-tree`; for merges only paths that differ from every parent).
- Reads all LFS locks once from Gitea's LFS endpoint (`/<owner>/<repo>.git/info/lfs/locks`) with the read only `pdm-bot` token from `/etc/gitea/pdm-hook.env`. Paths are compared without case, like Windows.
- Archive: refused unless the pusher is the admin account (`GITEA_ADMIN_USER`) and the push has `-o pdm-archive`. G4 seeding and the season rollover use that.
- Released files: stub until G5 (`PORTAL_HOOK_URL` is empty).
- If it cannot read the lock list, it refuses the push and says to try again (fails closed).
- Gitea's admin task "Resynchronize git hooks" may remove it. Run `bash server/hooks/install-hook.sh vault` again after that. `scripts/test-server.sh` checks that it is there.

# 6147 PDM Admin Guide

Use a personal Admins account in the portal. Use the separate Gitea server admin account for setup and repair scripts. Run Bash commands in Git Bash from the repo root. [Runbook](../RUNBOOK.md)

## Add people

1. For one person, open **Admin > People > Add a person**. Enter their name and a short, lower case user name. Use the **Admin** checkbox for a person approved to manage team access and locks.
2. For a roster, run `bash scripts/add-member.sh <user-name> "<display name>" Team` for each member. Use `Admins` for an approved admin. Open **Admin > People** and check each name and role.
3. Give each person only their own temporary password in private. For the portal, copy it before closing the dialog. For the script, read the named entry in your local secrets file. Ask them to sign in with a browser first and choose a new password.

## Reset a password or turn off an account

1. In **Admin > People**, find the person by user name.
2. Choose **Reset password**, confirm and give them the new temporary password in private. They must choose a new password at sign-in.
3. When someone leaves, ask them to check in and review **Who has what** for their locks. Choose **Turn off** and confirm. Use **Turn on** if they return. Their files and past check-ins stay in the vault.

## Break a lock

1. Open **Who has what**. Match the file and owner. Ask the owner to check in if you can. Breaking their lock can leave their changes stranded on that PC.
2. Choose **Break check out**, give the reason and confirm. Verify that the lock is gone and the reason appears in **Activity**.

## Restore a file

1. In the 6147 tab, get latest and open **History**. For a deleted file, open **Deleted files**, select it and choose **Restore**. If a folder was deleted, choose **All CAD files from the same deletion** to restore its parts together.
2. For a file that still exists, open its history and use **Open read-only** to check the old version. Then choose **Roll back as a new version** if that is the one the team needs. Release it again if the shop should make that version.
3. After the restore is sent, run **Get latest**. Open the file and an assembly or drawing that uses it.

## Rebuild or update the server

- **Rebuild.** Start with [Rebuild an empty container](../RUNBOOK.md#rebuild-an-empty-container). The scripts bring back the services and starter files. After disk loss, the repo cannot bring back the team vault history, accounts, or shop packages.
- **Update Gitea.** Follow [Upgrades](../RUNBOOK.md#upgrades). Read the release notes, pin the version and checksum, run setup, and test the result. A database change can make an older binary unsafe to start.
- **Release the add-in.** Follow [Add-in downloads and releases](../RUNBOOK.md#add-in-downloads-and-releases). Publish the new version, install it on one pilot PC and open the 6147 tab before raising the minimum.

## Start a season

1. In the portal, confirm you are viewing the real vault. Open **Admin > Season and subsystems**.
2. Set the new year and review subsystem names and folder paths. Read the save button and save the change. Keep past seasons in their existing folders.
3. Get latest on a pilot PC. Check the new folders and the season shown on **New number**. Update the seed and add the new Field and Kit of Parts files when they are ready. [Season steps](../RUNBOOK.md#season-and-subsystems-admin-page)

## Later

- **Team access.** The portal is at https://pdm.tonkabots.site/. Add people from the Admin page, then send them the download page.
- **Backups.** Wait for approval before setting up backups.
- **Cloudflare.** Put Cloudflare in front later. See DESIGN section 13 first, because of the upload limit.

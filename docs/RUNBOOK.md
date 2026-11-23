# Runbook

Admin steps for the 6147 PDM. Later prompts add to this file.

## Config
- Every value scripts need is in `config/hera.env`. Change it there, never in a script.
- A new key goes in both `config/hera.env` and `config/example.env`.
- For another server, copy `config/example.env` to `config/<name>.env`, fill it in, and run scripts with `PDM_CONFIG=config/<name>.env` (bash) or `$env:PDM_CONFIG = 'config\<name>.env'` (PowerShell).

Check the config:
```
bash scripts/check-config.sh
powershell -File scripts\Test-Config.ps1
```
Both print OK or FAIL for each check and end with "All checks passed".

## Secrets
- File: `C:\Users\Luke\.6147-pdm\secrets.env`, one `NAME=value` per line. Never commit, paste or log it.
- The names scripts need are in `config/secret-names.txt`. To add any that are missing (empty, existing lines untouched):
  ```
  powershell -File scripts\Initialize-Secrets.ps1
  ```
- Scripts fill in values themselves with `Set-PdmSecret`. When one does, copy the new value to your password manager.

## The container (CT 104)
All three scripts run from your PC in Git Bash, read `config/hera.env`, and are safe to run again.

1. Create and start it on hera:
   ```
   bash infra/hera/create-ct.sh
   ```
   Downloads the Debian template if needed, creates the CT, starts it, and saves its SSH host key in your `known_hosts`. If the CT already exists with the same hostname it just makes sure it is running. It stops if the id belongs to another guest, another node, or is in `PVE_PROTECTED_VMIDS`.
2. Set it up (updates, admin user, SSH, firewall, fail2ban):
   ```
   bash infra/container/run-base.sh
   ```
   The first run logs in as root. After that root login is off and it uses `pdmadmin` with sudo.
3. Check it:
   ```
   bash infra/container/check.sh
   bash infra/container/check.sh --reboot
   ```
   `--reboot` restarts the CT (not hera) first. Ends with "All checks passed".

Log in: `ssh pdmadmin@10.10.10.11`.

If you get locked out of SSH, go through hera: `ssh root@100.114.44.76`, then `pct enter 104`. To lift a fail2ban ban: `fail2ban-client unban <ip>`.

Start over from nothing (deletes everything in the CT, ask first): on hera `pct stop 104 && pct destroy 104`, then steps 1 to 3.

## Add-in build tools (Windows, no admin)
Install the pinned .NET SDK for your user (safe to run again):
```
powershell -File scripts\Install-DotnetSdk.ps1
```
It goes to `%LOCALAPPDATA%\Microsoft\dotnet` and is not put on PATH (the machine dotnet would win). Build scripts call it by full path.
Config keys: `DOTNET_SDK_VERSION`, `SW_INSTALL_DIR` (interop DLLs come from its `api\redist`), `ADDIN_INSTALL_DIR`.

## Add-in registration on a PC
SOLIDWORKS only loads add-ins listed in `HKLM\SOFTWARE\SolidWorks\Addins`. That one key needs admin, once per PC. Everything else is per user. Details: `docs/notes/spike-results.md`.

The G1 spike (`addin/Spike/README.md`) is not installed now. If you reinstall it, close SOLIDWORKS, then:
- After a rebuild, copy new files (no admin): `powershell -File addin\Spike\Register-Spike.ps1 -CopyOnly`
- Remove it (PowerShell as administrator, so the HKLM key goes too): `powershell -ExecutionPolicy Bypass -File "<repo>\addin\Spike\Register-Spike.ps1" -Unregister`

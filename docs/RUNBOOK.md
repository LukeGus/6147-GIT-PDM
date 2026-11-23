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

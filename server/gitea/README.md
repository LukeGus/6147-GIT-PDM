# server/gitea

PostgreSQL, Gitea and Caddy on the server (G3). Run from your PC:
- `run-setup.sh`: installs and configures all three (runs `setup.sh` in the container).
- `admin-setup.sh`: accounts, org, teams, the vault repo, branch protection, tokens, server hook.
- `*.template`: config files with `{{KEY}}` values filled from config and secrets.

See `docs/RUNBOOK.md`, "Git server".

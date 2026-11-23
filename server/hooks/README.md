# server/hooks

The vault's pre-receive hook (G3): refuses pushes that change files checked out by someone else or anything in Archive.
The released file check asks the portal API (`/api/hooks/check`). If the portal is down, check-ins stop with a plain message until it is back.
- `pre-receive`: the hook. Installed as `hooks/pre-receive.d/pdm` in the repo.
- `install-hook.sh <repo> [--remove]`: installs it and its settings (`/etc/gitea/pdm-hook.env`).
- `test-locks.sh --hook | --no-hook`: the lock test with two test users. Results: `docs/notes/lock-test.md`.

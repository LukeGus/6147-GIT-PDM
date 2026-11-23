# vault-seed

Starting content for the `frc6147/vault` repo. Format: `docs/vault-format.md`.

| Path | What |
|---|---|
| `content/` | The files that go into the vault: `.gitattributes`, `.gitignore`, `.pdm/`, folders with a README.txt. `@SEASON@` is filled in from config. |
| `render.sh` | Copies `content/` to a folder with config values filled in |
| `push-seed.sh` | Adds missing seed files to the vault and pushes. Never overwrites unless you name files: `bash vault-seed/push-seed.sh [repo] [--replace PATH...]` |
| `remove-folders.sh` | Removes vault folders that only hold README.txt files: `bash vault-seed/remove-folders.sh [--repo NAME] FOLDER...` |
| `migrate-per-year.sh` | One time move from the first G4 layout to the per year layout. Already run on the vault. Only removes README.txt files, stops if anything else is in the old folders. |
| `test-seed.sh` | Checks on this PC: schemas, examples, settings, folders, LFS and ignore rules. No server needed. |
| `test-vault.sh` | Round trip on the server with the test repo `pdm-seed-test`, then a read only check of the vault |
| `tests/` | Good and bad meta file examples for the schema checks |

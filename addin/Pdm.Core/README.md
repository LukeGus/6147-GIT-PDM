# Pdm.Core

All PDM logic, no UI (netstandard2.0), shared by the add-in, pdm.exe and the tests.

- `PdmSettings`, `PdmPaths`, `PdmSession`, `Log`: settings from `pdm.settings.json`, folders, one person's session, logs without tokens.
- `Auth/`: Gitea OAuth2 with loopback and PKCE, refresh, Windows Credential Manager, the git credential helper.
- `Git/GitRunner`: runs only the bundled Git, never the PC's Git setup.
- `Portal/`: portal API client and the live event stream.
- `Vault/`: setup, status, get latest, check out, check in, undo, offline queue, previews, data card rules and meta files. `ICadHost` is how SOLIDWORKS plugs in.

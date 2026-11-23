# portal

The 6147 portal: part numbers, search, 3D previews, BOMs, shop page.

- `api/`: the portal API (G5). See `api/README.md`.
- `api.Tests/`: unit and integration tests. `bash portal/api.Tests/run-tests.sh` (all) or `--unit`.
- `run-deploy.sh`: builds the API on this PC and installs it in the CT.
- `reindex.sh`: rebuilds the file index from the Git history (recovery).
- `web/`: the web app (G6).
- `global.json` pins the .NET SDK and the test runner; `dotnet-tools.json` pins `dotnet-ef`.

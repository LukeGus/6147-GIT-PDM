# addin

The SOLIDWORKS add-in that hides Git from students (G7; G8 adds features, G9 the installer).

| Folder or file | What |
|---|---|
| `Pdm.Core/` | All PDM logic, no UI (netstandard2.0): sign in, Git runner, setup, status, get latest, check out, check in, undo, offline queue, previews, logs |
| `Pdm.AddIn/` | The COM add-in (.NET Framework 4.8, x64) with the 6147 task pane (WPF) |
| `Pdm.Cli/` | `pdm.exe`: the same features from a terminal, and the git credential helper |
| `Pdm.Tests/` | Unit tests and integration tests against the real Gitea (`run-tests.sh`) |
| `tools/Get-Tools.ps1` | Downloads the pinned MinGit and git-lfs, checks SHA256 |
| `Build-Addin.ps1` | Builds and stages a ready copy in `out/` with `pdm.settings.json` from config |
| `Install-Dev.ps1` | Installs `out/` for this Windows user (no admin) |
| `Register-Machine.ps1` | The one admin key per PC |
| `login-second-user.sh` | Signs pdm.exe in as the second test person |
| `Spike/` | The G1 test add-in, kept as a reference |

How to build, install, test and fix: `docs/RUNBOOK.md`, section "The 6147 PDM add-in". Look: `docs/UI.md` section 8.

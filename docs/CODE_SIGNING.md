# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## What is signed

Only files built from this repo by the GitHub Actions workflow [`addin.yml`](../.github/workflows/addin.yml):
- `Frc6147.Pdm.AddIn.dll`, `Frc6147.Pdm.Core.dll` and `pdm.exe`
- The installers: `6147-PDM-<version>-Setup.exe`, `6147-PDM-<version>.msi` and `6147-PDM-<version>-Machine.msi`

Files from other open source projects that ship with the add-in (MinGit, Git LFS and NuGet libraries) are not signed by us. Most are already signed by their own authors.

## Team roles

| Role | Who |
|---|---|
| Authors (write code) | [Luke (LukeGus)](https://github.com/LukeGus) |
| Reviewers (check changes from other people) | [Luke (LukeGus)](https://github.com/LukeGus) |
| Approvers (approve each signed release) | [Luke (LukeGus)](https://github.com/LukeGus) |

Everyone in these roles uses multi-factor authentication on GitHub and SignPath.

## Privacy

This program only talks to the server the team runs. It sends nothing to anyone else. See [PRIVACY.md](PRIVACY.md) for what it sends and when.

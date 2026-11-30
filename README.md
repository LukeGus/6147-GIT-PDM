# 6147 PDM

A PDM for FRC Team 6147, built on Git and Git LFS because we have no SOLIDWORKS PDM license.
Gitea, PostgreSQL, the 6147 portal and Caddy run on one Debian 13 Vultr server at https://pdm.tonkabots.site/.
A SOLIDWORKS add-in gives students Get latest, Check out and Check in without ever touching Git.
Read [docs/DESIGN.md](docs/DESIGN.md) for how it works and [docs/STATE.md](docs/STATE.md) for what exists now.

## Download

Get the add-in installers from [Releases](https://github.com/LukeGus/6147-GIT-PDM/releases). Team members can also use the Downloads page on the portal.
Builds come from GitHub Actions ([addin.yml](.github/workflows/addin.yml)). Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). See the [code signing policy](docs/CODE_SIGNING.md) and [privacy](docs/PRIVACY.md).

## License

[MIT](LICENSE). SOLIDWORKS is a trademark of Dassault Systemes. This project is not made by or tied to Dassault Systemes.

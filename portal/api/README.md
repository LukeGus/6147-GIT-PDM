# portal/api

The portal API (G5): ASP.NET Core on .NET 10, EF Core with PostgreSQL. Runs on the server as `pdm-portal.service` on 127.0.0.1:5080, behind Caddy at `https://pdm.tonkabots.site/api`. The full spec is at `/api/openapi.json`.

## Signing in
- Web: open `/api/auth/login?returnUrl=/`. The portal sends you to Gitea (auth code + PKCE), then sets the `pdm_session` cookie. Cookie requests that change data must send the header `X-Pdm-Csrf: 1`.
- Add-in: read `/api/auth/config`, sign in to Gitea yourself with the public client, a loopback redirect (`http://127.0.0.1:<any port>/callback`) and PKCE. Then send `Authorization: Bearer <token>`. The same token works for Git over HTTP.
- Every endpoint needs a member of the Gitea team `Team` or `Admins`. Breaking locks and running the indexer by hand need `Admins`.

## Endpoints
| What | Endpoint |
|---|---|
| Who am I | `GET /api/me` |
| Subsystems | `GET /api/subsystems` |
| New part number | `POST /api/numbers {subsystem, kind, description?}` (kind `part` or `assembly`), `GET /api/numbers/mine` |
| Search | `GET /api/search?q=` (number, name, path, property values) |
| File | `GET /api/files/{id}`, `GET /api/files/by-path?path=` |
| Delete a checked-in CAD file | `DELETE /api/files/{id}?versionId=&confirmReleased=` (checked-in CAD with no checkout or active revise, recoverable from Deleted) |
| History, BOM, where used | `GET /api/files/{id}/history`, `/bom?commit=`, `/where-used?commit=` |
| Release, revise | `POST /api/files/{id}/release {commit?, comment}`, `POST /api/files/{id}/revise {reason}`, `GET /api/files/{id}/releases`, `GET /api/releases/{id}` |
| Manufacturing files | `PUT` and `GET /api/releases/{id}/done/{name}` (pdf, dxf, dwg, step, stp, stl, 3mf, zip) |
| Previews | `PUT` and `GET /api/blobs/{lfs oid}/preview.png` or `preview.glb` |
| Locks | `GET /api/locks`, `POST /api/locks/refresh`, `POST /api/locks/{id}/break {reason}` (admins) |
| Activity, deleted files | `GET /api/activity?before=&limit=`, `GET /api/deleted` |
| Live events | `GET /api/events` (Server-Sent Events: `lock`, `push`, `release`, `revise`, `number`, `ping`) |
| Indexer | `GET /api/index/status`, `POST /api/index/run` (admins) |
| Folders (G6) | `GET /api/tree?path=` (folders from Git, files with state and who has them checked out) |
| Newest releases (G6) | `GET /api/releases?limit=` |
| Done | `GET /api/done` (released parts by Process, with shop files and made marks), `PUT /api/done/{releaseId}/made {made}` |
| Download a version (G6) | `GET /api/files/{id}/versions/{versionId}/download` (streamed from Gitea, old versions get the short commit in the name) |
| Admin (G6, admins) | `GET /api/repos`, `GET` and `POST /api/admin/users`, `POST /api/admin/users/{login}/disable`, `/enable`, `/reset-password`, `GET` and `PUT /api/admin/settings`, `GET /api/admin/storage`, `GET /api/admin/clients` |
| For Gitea and the hook | Loopback only. `POST /api/hooks/gitea` (signed webhook), `GET` or `POST /api/hooks/check` (hook secret) |

Most list endpoints take `?repo=`; the default is the vault.

The add-in should send `X-Pdm-Client: addin/<version>` on every request. The portal remembers the newest version per person (at most every 10 minutes) for Admin, Add-in versions.

Turning an account off in the portal blocks it at once, also an open web session. Accounts turned off in Gitea itself lose portal access within 5 minutes.

## How it works
- `Indexing/`: a mirror clone per repo in `/var/lib/pdm-portal/repos`, fetched as `pdm-portal`. Each new commit is read with `git diff-tree` and `git cat-file`; `.pdm/meta/*.json` gives number, properties and references, LFS pointers give the oid. If the history was rewritten, the repo is indexed again from the start.
- `Numbers/`: one `number_counters` row per season and subsystem, locked by an upsert while a number is picked.
- `Workflow/`: release, revise and the hook check.
- `Storage/`: files on disk under `/var/lib/pdm-portal/files/<oid[0..2]>/<oid>/`.

## Commands
- `Pdm.Portal migrate`: updates the database (run by `deploy.sh`).
- `Pdm.Portal reindex --from-scratch`: rebuilds the index (use `bash portal/reindex.sh`).

## Files
- `gitea-setup.sh`: service account, OAuth apps, webhooks, hook settings (PC side).
- `deploy/`: `deploy.sh` (runs in the CT), the systemd unit and env templates. `../run-deploy.sh` builds and ships.
- New migration: `cd portal/api && dotnet tool run dotnet-ef migrations add <Name> -o Data/Migrations`.

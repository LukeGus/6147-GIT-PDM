# portal/web

The portal web app (G6): React, Vite, TypeScript and three.js. Caddy serves it on port 80 from `PORTAL_WEB_DIR/current` in the CT, and sends `/api` to the portal API. The look and words follow `docs/UI.md`.

## Pages
| Address | What |
|---|---|
| `/` | Home: my check outs, recent activity, recently released |
| `/search?q=` | All search results (the top bar search shows the first 8) |
| `/files/<id>` | File page: 3D preview (orbit, fit, section, measure) or picture, data card, history with downloads, where used, BOM with CSV export, releases |
| `/browse/<folder>` | Vault folders |
| `/shop` | Released parts by process, shop files, "made it" boxes |
| `/checkouts` | Who has what, oldest first. Admins can break a check out |
| `/numbers` | Get a part number without SOLIDWORKS |
| `/deleted` | Deleted files and how to get them back |
| `/admin` | People, season and subsystems, storage and test data, add-in versions (admins only) |

## Layout
- `src/styles/tokens.css`: every color, space, radius and type size. Nothing else sets those.
- `src/ui/`: the shared components (button, inputs, table styles, badges, status, tabs, dialog, toast, empty state, skeleton).
- `src/api/`: fetch wrapper (CSRF header, plain errors, sign in on 401) and react-query hooks.
- `src/lib/live.ts`: listens to `/api/events` and reloads what changed.
- `src/viewer/`: the three.js viewer, loaded only on file pages.

## Commands
Run from this folder. Needs Node.js `NODE_MAJOR` from config (24).
- `npm ci` once.
- `npm run typecheck` and `npm test`: type check and unit tests (Vitest).
- `npm run dev`: dev server on http://localhost:5173 with `/api` sent to the real portal. Sign in does not work there (the cookie belongs to the portal address), so use it for layout work only.
- `bash run-deploy.sh` (from the repo root: `bash portal/web/run-deploy.sh`): checks, builds and installs in the CT.
- `bash e2e/run.sh`: seeds the test repo with `e2e/seed.sh`, then runs the Playwright tests against the deployed portal and saves screenshots to `docs/screenshots/g6`.

## Test data
`e2e/seed.sh` remakes `PORTAL_TEST_REPO` with an intake assembly, parts, a drawing, history, a deleted part, previews, releases with shop files and two check outs. To look at it in the browser, go to Admin, Storage and test data, Show data from. The portal tests in `portal/api.Tests` and `scripts/test-server.sh` remake the same repo, so run the seed again after them.

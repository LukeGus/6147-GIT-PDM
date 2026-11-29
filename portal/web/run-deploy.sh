#!/usr/bin/env bash
# Builds the portal web app on this PC and installs it in the container. Run from your PC:
#   bash portal/web/run-deploy.sh
# Needs Node.js (NODE_MAJOR in config). Type checks and unit tests must pass first. Safe to run again.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_HOSTNAME CT_IP CT_ADMIN_USER PORTAL_WEB_DIR PORTAL_URL NODE_MAJOR

command -v node >/dev/null 2>&1 || pdm_die "Node.js is not installed. Install Node.js $NODE_MAJOR LTS from nodejs.org."
major="$(node -p 'process.versions.node.split(".")[0]')"
[[ "$major" == "$NODE_MAJOR" ]] || pdm_die "Node.js $NODE_MAJOR is needed, this PC has $(node -v)."

sha="$(git -C "$PDM_ROOT" rev-parse --short=10 HEAD)"
git -C "$PDM_ROOT" diff --quiet HEAD -- portal/web || sha="$sha-dirty"
RELEASE="$(date +%Y%m%d-%H%M%S)-$sha"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$here"
pdm_log "Installing packages"
npm ci --no-audit --no-fund --loglevel=error >&2
pdm_log "Type check and unit tests"
npm run --silent typecheck >&2
npx vitest run --reporter=dot >&2
pdm_log "Building $RELEASE"
npx vite build --logLevel warn >&2
[[ -f dist/index.html ]] || pdm_die "The build made no index.html"

mkdir -p "$work/run"
tar -C dist --owner=0 --group=0 -czf "$work/run/web.tar.gz" .
cp "$here/deploy/deploy.sh" "$work/run/"
pdm_write_env "$work/run/env.sh" RELEASE PORTAL_WEB_DIR

pdm_log "Installing on $CT_HOSTNAME ($CT_IP), $(du -h "$work/run/web.tar.gz" | cut -f1) to send"
pdm_ct_run_dir "$work/run" deploy.sh
code="$(curl -s -o /dev/null -w '%{http_code}' "$PORTAL_URL")"
[[ "$code" == 200 ]] || pdm_die "The web app answers $code at $PORTAL_URL"
pdm_log "Done. Web app: $PORTAL_URL"

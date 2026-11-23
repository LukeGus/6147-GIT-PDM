#!/usr/bin/env bash
# Installs a web app build in the container. Run as root by portal/web/run-deploy.sh. Safe to run again.
# Reads env.sh and web.tar.gz from its own folder. Caddy serves PORTAL_WEB_DIR/current, so the switch is one link.
set -euo pipefail
cd "$(dirname "$0")"
log() { printf '[ct] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root"
# shellcheck disable=SC1091
source ./env.sh
for k in RELEASE PORTAL_WEB_DIR; do [[ -n "${!k:-}" ]] || die "$k is not set"; done

install -d -m 755 -o root -g root "$PORTAL_WEB_DIR" "$PORTAL_WEB_DIR/releases"
dest="$PORTAL_WEB_DIR/releases/$RELEASE"
if [[ ! -f "$dest/index.html" ]]; then
    log "Unpacking web release $RELEASE"
    rm -rf "$dest.tmp"
    install -d -m 755 "$dest.tmp"
    tar --no-same-owner -xzf web.tar.gz -C "$dest.tmp"
    chmod -R u=rwX,go=rX "$dest.tmp"
    [[ -f "$dest.tmp/index.html" ]] || die "The package has no index.html"
    mv "$dest.tmp" "$dest"
fi

# Swap the link in one step so nobody gets a half new app.
ln -sfn "$dest" "$PORTAL_WEB_DIR/current.tmp"
mv -T "$PORTAL_WEB_DIR/current.tmp" "$PORTAL_WEB_DIR/current"

# Keep the newest 5 releases. Old asset files stay around a while for open browser tabs.
mapfile -t old < <(ls -1t "$PORTAL_WEB_DIR/releases" | tail -n +6)
for r in "${old[@]}"; do
    [[ "$PORTAL_WEB_DIR/releases/$r" != "$dest" ]] && rm -rf "${PORTAL_WEB_DIR:?}/releases/$r" && log "Removed old web release $r"
done
log "Web release $RELEASE is live"

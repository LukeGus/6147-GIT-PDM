#!/usr/bin/env bash
# Installs a portal build in the container. Run as root by portal/run-deploy.sh. Safe to run again.
# Reads env.sh (config values and secrets) and app.tar.gz from its own folder, which run-deploy.sh deletes afterwards.
set -euo pipefail
cd "$(dirname "$0")"
log() { printf '[ct] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root"
# shellcheck disable=SC1091
source ./env.sh

KEYS=(RELEASE PORTAL_USER PORTAL_DIR PORTAL_DATA_DIR PORTAL_CONFIG_DIR PORTAL_INTERNAL_PORT POSTGRES_PORT PORTAL_DB_NAME
    PORTAL_DB_USER PORTAL_DB_PASSWORD PORTAL_URL GITEA_URL GITEA_INTERNAL_PORT GITEA_ORG VAULT_REPO VAULT_BRANCH ARCHIVE_DIR
    PORTAL_EXTRA_REPOS GITEA_TEAM_ALL GITEA_TEAM_ADMINS PORTAL_GITEA_USER PORTAL_GITEA_TOKEN PORTAL_OAUTH_CLIENT_ID
    PORTAL_OAUTH_CLIENT_SECRET ADDIN_OAUTH_CLIENT_ID ADDIN_OAUTH_REDIRECT WEBHOOK_SECRET HOOK_SHARED_SECRET
    PORTAL_LOCK_POLL_SECONDS PORTAL_MAX_PREVIEW_MB PORTAL_MAX_SHOP_FILE_MB PORTAL_MAX_CHECKIN_MB PORTAL_WEB_CLIENT PORTAL_VAULT_PATH ADDIN_TEMPLATES_DIR PORTAL_SYSTEM_USER_PREFIX USER_EMAIL_DOMAIN
    ADDIN_MIN_VERSION ADDIN_UPDATE_URL GITEA_ADMIN_USER)
for k in "${KEYS[@]}"; do [[ -n "${!k:-}" ]] || die "$k is not set"; done

render() {
    local text key
    text="$(cat "$1")"
    for key in "${KEYS[@]}"; do text="${text//\{\{$key\}\}/${!key}}"; done
    [[ "$text" != *'{{'* ]] || die "Unfilled value in $1: $(grep -o '{{[A-Z_]*}}' <<< "$text" | head -1)"
    printf '%s\n' "$text"
}

# Installs content from stdin to a file if it differs. Returns 0 if the file changed.
put_file() {
    local dest="$1" mode="$2" owner="$3" tmp
    tmp="$(mktemp)"
    cat > "$tmp"
    if [[ -f "$dest" ]] && cmp -s "$tmp" "$dest"; then
        rm -f "$tmp"; chmod "$mode" "$dest"; chown "$owner" "$dest"
        return 1
    fi
    install -m "$mode" -o "${owner%:*}" -g "${owner#*:}" "$tmp" "$dest"
    rm -f "$tmp"
    log "Wrote $dest"
}

if ! id "$PORTAL_USER" >/dev/null 2>&1; then
    adduser --system --group --home "$PORTAL_DATA_DIR" --no-create-home --shell /usr/sbin/nologin \
        --gecos '6147 PDM portal' "$PORTAL_USER"
fi
install -d -m 755 -o root -g root "$PORTAL_DIR" "$PORTAL_DIR/releases"
install -d -m 750 -o "$PORTAL_USER" -g "$PORTAL_USER" "$PORTAL_DATA_DIR"
install -d -m 750 -o root -g "$PORTAL_USER" "$PORTAL_CONFIG_DIR"

dest="$PORTAL_DIR/releases/$RELEASE"
if [[ ! -x "$dest/Pdm.Portal" ]]; then
    log "Unpacking release $RELEASE"
    rm -rf "$dest.tmp"
    install -d -m 755 "$dest.tmp"
    tar --no-same-owner -xzf app.tar.gz -C "$dest.tmp"
    chmod -R u=rwX,go=rX "$dest.tmp"
    chmod 755 "$dest.tmp/Pdm.Portal"
    mv "$dest.tmp" "$dest"
fi

changed=0
render portal.env.template | put_file "$PORTAL_CONFIG_DIR/portal.env" 640 "root:$PORTAL_USER" && changed=1
if render portal.service.template | put_file /etc/systemd/system/pdm-portal.service 644 root:root; then
    systemctl daemon-reload
    changed=1
fi

log "Updating the database"
runuser -u "$PORTAL_USER" -- env HOME="$PORTAL_DATA_DIR" bash -c \
    'set -a; . "$1"; set +a; cd "$2"; exec ./Pdm.Portal migrate' _ "$PORTAL_CONFIG_DIR/portal.env" "$dest" >&2

if [[ "$(readlink "$PORTAL_DIR/current" 2>/dev/null)" != "$dest" ]]; then
    ln -sfn "$dest" "$PORTAL_DIR/current"
    changed=1
fi
systemctl enable pdm-portal >/dev/null 2>&1
if ((changed)) || ! systemctl is-active --quiet pdm-portal; then
    log "Starting the portal"
    systemctl restart pdm-portal
fi
for _ in $(seq 1 60); do
    curl -fsS "http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/health" >/dev/null 2>&1 && break
    sleep 1
done
curl -fsS "http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/health" >/dev/null || die "The portal did not come up. See: journalctl -u pdm-portal"

# Keep the newest 3 releases.
mapfile -t old < <(ls -1t "$PORTAL_DIR/releases" | tail -n +4)
for r in "${old[@]}"; do
    [[ "$PORTAL_DIR/releases/$r" != "$dest" ]] && rm -rf "${PORTAL_DIR:?}/releases/$r" && log "Removed old release $r"
done
log "Portal release $RELEASE is up on 127.0.0.1:$PORTAL_INTERNAL_PORT"

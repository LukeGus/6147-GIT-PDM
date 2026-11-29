#!/usr/bin/env bash
# Restores the copy made by scripts/migrate-server.sh. Runs as root on the new server. Safe to run again.
set -euo pipefail
log() { printf '[srv] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root"
for v in STAGE DIRS GITEA_DB_NAME GITEA_DB_USER PORTAL_DB_NAME PORTAL_DB_USER PORTAL_TEST_DB_NAME PORTAL_TEST_DB_USER \
    GITEA_USER PORTAL_USER PORTAL_DATA_DIR GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_INTERNAL_PORT POSTGRES_PORT; do
    [[ -n "${!v:-}" ]] || die "$v is not set"
done
dump="$STAGE/var/tmp/pdm-move"

log "Checking every file against the old server's checksums"
(cd "$STAGE" && sha256sum -c --quiet "$dump/manifest.sha256") || die "Checksums do not match, nothing was changed"
log "$(wc -l < "$dump/manifest.sha256") files match"

systemctl stop pdm-portal 2>/dev/null || true
systemctl stop gitea

log "Databases"
restore_db() {
    local db="$1" owner="$2"
    runuser -u postgres -- psql -q -v ON_ERROR_STOP=1 -p "$POSTGRES_PORT" -d postgres <<SQL
DROP DATABASE IF EXISTS "$db" WITH (FORCE);
CREATE DATABASE "$db" OWNER "$owner" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'en_US.UTF-8' LC_CTYPE 'en_US.UTF-8';
REVOKE CONNECT ON DATABASE "$db" FROM PUBLIC;
GRANT CONNECT ON DATABASE "$db" TO "$owner";
SQL
    runuser -u postgres -- pg_restore -p "$POSTGRES_PORT" -d "$db" --no-owner --no-privileges --role="$owner" \
        --exit-on-error --single-transaction < "$dump/$db.dump"
    log "Restored $db"
}
restore_db "$GITEA_DB_NAME" "$GITEA_DB_USER"
restore_db "$PORTAL_DB_NAME" "$PORTAL_DB_USER"
restore_db "$PORTAL_TEST_DB_NAME" "$PORTAL_TEST_DB_USER"

if ! id "$PORTAL_USER" >/dev/null 2>&1; then
    adduser --system --group --home "$PORTAL_DATA_DIR" --no-create-home --shell /usr/sbin/nologin \
        --gecos '6147 PDM portal' "$PORTAL_USER"
fi

log "Files"
for d in $DIRS; do
    install -d "/$d"
    rsync -aHAX --delete "$STAGE/$d/" "/$d/"
done
chown -R "$GITEA_USER:$GITEA_USER" "$GITEA_DATA_DIR"
chown -R "$PORTAL_USER:$PORTAL_USER" "$PORTAL_DATA_DIR"

log "Starting Gitea"
systemctl start gitea
for _ in $(seq 1 60); do curl -fsS "http://127.0.0.1:$GITEA_INTERNAL_PORT/api/healthz" >/dev/null 2>&1 && break; sleep 1; done
curl -fsS "http://127.0.0.1:$GITEA_INTERNAL_PORT/api/healthz" >/dev/null || die "Gitea did not come up. See: journalctl -u gitea"
# The repo hooks call /usr/local/bin/gitea and the config path, which are the same here, so they are kept as they are.
rm -rf "$STAGE"
log "Restore done"

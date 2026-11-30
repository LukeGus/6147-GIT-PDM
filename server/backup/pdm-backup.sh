#!/usr/bin/env bash
# Nightly backup of the PDM to Cloudflare R2 with restic. Installed as /usr/local/sbin/pdm-backup by setup.sh.
# pdm-backup run      dump the databases, back up, drop old backups (systemd runs this every night)
# pdm-backup check    read part of the backup, restore the latest one to a test folder and compare it
# pdm-backup status   show the last backups. Fails if the last good one is too old
# pdm-backup lock-test  prove the server's own key cannot delete a locked file
# pdm-backup restic ... run any restic command with the right settings
set -euo pipefail
log() { printf '[backup] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root (sudo pdm-backup ...)"

# shellcheck disable=SC1091
source /etc/pdm-backup/backup.conf
set -a
# shellcheck disable=SC1091
source /etc/pdm-backup/restic.env
set +a
STATE_DIR=/var/lib/pdm-backup
mkdir -p "$STATE_DIR"

exec 9> /run/pdm-backup.lock
flock -n 9 || die "Another backup is running"

# Report runs to Healthchecks.io when server/monitor is set up. Silence or a failure sends an email.
CLEANUP=""
PING=""
if [[ -f /etc/pdm-monitor/ping.env ]]; then
    # shellcheck disable=SC1091
    source /etc/pdm-monitor/ping.env
    case "${1:-}" in
        run) PING="${HC_PING_BACKUP:-}" ;;
        check | lock-test) PING="${HC_PING_RESTORE:-}" ;;
    esac
fi
hc_ping() { [[ -n "$PING" ]] && curl -fsS --max-time 10 --retry 5 -o /dev/null --data-binary @- "$PING$1" || true; }
on_exit() {
    local rc=$?
    [[ -n "$CLEANUP" ]] && rm -rf "$CLEANUP"
    { echo "pdm-backup ${1:-} on $BACKUP_HOST ended with exit code $rc"
      [[ -n "${INVOCATION_ID:-}" ]] && journalctl -q -o cat _SYSTEMD_INVOCATION_ID="$INVOCATION_ID" -n 40 2>/dev/null
    } | hc_ping "/$rc"
}
if [[ -n "$PING" ]]; then
    echo "pdm-backup ${1:-} started" | hc_ping /start
    trap 'on_exit "${1:-}"' EXIT
else
    trap '[[ -n "$CLEANUP" ]] && rm -rf "$CLEANUP"' EXIT
fi


# Signed S3 request to R2 with the server's key. The key goes in on stdin, not the command line.
r2() {
    local method="$1" key="$2"
    shift 2
    printf 'user = "%s:%s"\n' "$AWS_ACCESS_KEY_ID" "$AWS_SECRET_ACCESS_KEY" |
        curl -sS -K - --aws-sigv4 "aws:amz:auto:s3" -X "$method" -o /dev/null -w '%{http_code}' "$@" \
            "https://$R2_ACCOUNT_ID.r2.cloudflarestorage.com/$BACKUP_BUCKET/$key"
}

dump_databases() {
    mkdir -p "$BACKUP_STAGING_DIR"
    chmod 700 "$BACKUP_STAGING_DIR"
    local db
    for db in $BACKUP_DATABASES; do
        runuser -u postgres -- pg_dump -Fc -p "$POSTGRES_PORT" -d "$db" > "$BACKUP_STAGING_DIR/$db.dump.tmp"
        mv -f "$BACKUP_STAGING_DIR/$db.dump.tmp" "$BACKUP_STAGING_DIR/$db.dump"
    done
    runuser -u postgres -- pg_dumpall --globals-only --no-role-passwords -p "$POSTGRES_PORT" > "$BACKUP_STAGING_DIR/globals.sql.tmp"
    mv -f "$BACKUP_STAGING_DIR/globals.sql.tmp" "$BACKUP_STAGING_DIR/globals.sql"
    log "Dumped databases: $BACKUP_DATABASES"
}

cmd_run() {
    local paths=() excludes=() p
    for p in $BACKUP_PATHS; do [[ -e "$p" ]] && paths+=("$p"); done
    for p in $BACKUP_EXCLUDES; do excludes+=(--exclude "$p"); done
    dump_databases
    restic unlock >/dev/null 2>&1 || true
    restic backup --host "$BACKUP_HOST" --tag nightly "${excludes[@]}" "${paths[@]}" "$BACKUP_STAGING_DIR"
    date +%s > "$STATE_DIR/last-backup"
    # Every backup newer than the lock is kept, so forget never touches a locked file.
    restic forget --host "$BACKUP_HOST" --keep-within "${BACKUP_KEEP_DAYS}d" --keep-monthly "$BACKUP_KEEP_MONTHS"
    if [[ "$(date +%u)" == 7 ]]; then
        # Only drops files no backup uses any more, and never repacks, so it does not touch new locked files.
        if restic prune --max-unused unlimited; then log "Prune done"; else log "Prune had errors, it tries again next week"; fi
    fi
    log "Backup done"
}

psql_() { runuser -u postgres -- psql -X -q -t -A -v ON_ERROR_STOP=1 -p "$POSTGRES_PORT" "$@"; }

# Loads a dump into a scratch database, then checks it has the same tables as the live one and some rows.
restore_db() {
    local db="$1" dump="$2" test="pdm_restore_test_$1" live got rows rc=0
    psql_ -d postgres -c "DROP DATABASE IF EXISTS $test"
    psql_ -d postgres -c "CREATE DATABASE $test"
    runuser -u postgres -- pg_restore --exit-on-error --no-owner --no-acl -p "$POSTGRES_PORT" -d "$test" < "$dump" || rc=1
    local q="SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')"
    live="$(psql_ -d "$db" -c "$q")"
    got="$(psql_ -d "$test" -c "$q")"
    psql_ -d "$test" -c "ANALYZE" && rows="$(psql_ -d "$test" -c "SELECT coalesce(sum(n_live_tup), 0) FROM pg_stat_user_tables")"
    psql_ -d postgres -c "DROP DATABASE IF EXISTS $test"
    log "     $db: $got tables (live $live), about $rows rows"
    ((rc == 0)) && [[ "$got" == "$live" ]] && ((rows > 0))
}

cmd_check() {
    restic check --read-data-subset="${BACKUP_CHECK_PERCENT}%"
    local need free
    need="$(restic stats latest --host "$BACKUP_HOST" --mode restore-size --json | jq -r .total_size)"
    free="$(df --output=avail -B1 "$(dirname "$BACKUP_RESTORE_DIR")" | tail -1)"
    ((free > need + 2 * 1024 * 1024 * 1024)) || die "Not enough free space on the data disk for the restore test"
    rm -rf "$BACKUP_RESTORE_DIR"
    mkdir -p "$BACKUP_RESTORE_DIR"
    chmod 700 "$BACKUP_RESTORE_DIR"
    CLEANUP="$BACKUP_RESTORE_DIR"
    restic restore latest --host "$BACKUP_HOST" --target "$BACKUP_RESTORE_DIR"
    local r="$BACKUP_RESTORE_DIR" fails=0 n=0 f db
    for db in $BACKUP_DATABASES; do
        if restore_db "$db" "$r$BACKUP_STAGING_DIR/$db.dump"; then log "OK   $db dump loads into a test database"; else log "FAIL $db dump"; fails=$((fails + 1)); fi
    done
    # LFS files never change, so every restored one must match the live copy.
    while IFS= read -r -d '' f; do
        n=$((n + 1))
        if [[ -f "${f#"$r"}" ]] && ! cmp -s "$f" "${f#"$r"}"; then log "FAIL LFS file differs: ${f#"$r"}"; fails=$((fails + 1)); fi
    done < <(find "$r$GITEA_LFS_DIR" -type f -print0)
    log "Compared $n LFS files"
    while IFS= read -r -d '' f; do
        if git -c safe.directory='*' -C "$f" fsck --no-dangling --no-progress > /dev/null 2>&1; then log "OK   repo ${f#"$r"}"; else log "FAIL repo ${f#"$r"}"; fails=$((fails + 1)); fi
    done < <(find "$r$GITEA_REPO_ROOT" -mindepth 2 -maxdepth 2 -type d -name '*.git' -print0)
    ((fails == 0)) || die "Restore test failed ($fails problems)"
    date +%s > "$STATE_DIR/last-check"
    log "Restore test passed"
}

cmd_status() {
    local now last check age
    now="$(date +%s)"
    last="$(cat "$STATE_DIR/last-backup" 2>/dev/null || echo 0)"
    check="$(cat "$STATE_DIR/last-check" 2>/dev/null || echo 0)"
    restic snapshots --host "$BACKUP_HOST" --compact --latest 5
    if ((check > 0)); then echo "Last restore test: $(date -d "@$check" '+%Y-%m-%d %H:%M')"; else echo "Last restore test: never"; fi
    age=$(((now - last) / 3600))
    if ((last == 0)); then echo "Last good backup: never"; exit 1; fi
    echo "Last good backup: $(date -d "@$last" '+%Y-%m-%d %H:%M') ($age hours ago)"
    ((age <= BACKUP_MAX_AGE_HOURS)) || { echo "Too old: more than $BACKUP_MAX_AGE_HOURS hours"; exit 1; }
}

cmd_lock_test() {
    local key code
    key="$BACKUP_LOCK_TEST_PREFIX$(date +%Y%m%d-%H%M%S)"
    code="$(printf 'lock test\n' | r2 PUT "$key" --data-binary @-)"
    [[ "$code" == 200 ]] || die "Could not write the lock test file (HTTP $code)"
    code="$(r2 DELETE "$key")"
    [[ "$code" == 409 ]] || die "The server's key deleted a locked file (HTTP $code). Run server/backup/run-bucket.sh"
    log "Lock works: the server's key cannot delete locked files"
}

case "${1:-}" in
    run) cmd_run ;;
    check) cmd_check ;;
    status) cmd_status ;;
    lock-test) cmd_lock_test ;;
    restic) shift; restic "$@" ;;
    *) die "Use: pdm-backup run | check | status | lock-test | restic ..." ;;
esac

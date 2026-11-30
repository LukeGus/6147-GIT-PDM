#!/usr/bin/env bash
# Makes the R2 backup bucket and its lock rules. Run from your PC: bash server/backup/run-bucket.sh
# Needs a Cloudflare login first: npx wrangler@<WRANGLER_VERSION> login. Safe to run again.
# The lock rules stop anyone, even with the server's R2 key, from deleting or changing backup data and
# snapshots for BACKUP_LOCK_DAYS. restic's index and lock files are left unlocked so restic can still run.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config
pdm_require BACKUP_BUCKET BACKUP_PREFIX BACKUP_LOCK_DAYS BACKUP_KEEP_DAYS WRANGLER_VERSION
((BACKUP_KEEP_DAYS > BACKUP_LOCK_DAYS)) || pdm_die "BACKUP_KEEP_DAYS must be more than BACKUP_LOCK_DAYS"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
wr() { npx --yes "wrangler@$WRANGLER_VERSION" --cwd "$work" "$@"; }

wr whoami >/dev/null 2>&1 || pdm_die "Not logged in to Cloudflare. Run: npx wrangler@$WRANGLER_VERSION login"

if wr r2 bucket list 2>/dev/null | grep -Eq "^name: +$BACKUP_BUCKET\$"; then
    pdm_log "Bucket $BACKUP_BUCKET is there"
else
    pdm_log "Making bucket $BACKUP_BUCKET"
    wr r2 bucket create "$BACKUP_BUCKET"
fi

secs=$((BACKUP_LOCK_DAYS * 86400))
rule() { printf '{"id":"%s","enabled":true,"prefix":"%s","condition":{"type":"Age","maxAgeSeconds":%s}}' "$1" "$2" "$3"; }
{
    printf '{"rules":['
    rule restic-data "$BACKUP_PREFIX/data/" "$secs"; printf ','
    rule restic-snapshots "$BACKUP_PREFIX/snapshots/" "$secs"; printf ','
    rule restic-keys "$BACKUP_PREFIX/keys/" "$secs"; printf ','
    rule restic-config "$BACKUP_PREFIX/config" "$secs"; printf ','
    rule lock-test "$BACKUP_PREFIX-lock-test/" 86400
    printf ']}\n'
} > "$work/locks.json"
file="$work/locks.json"
command -v cygpath >/dev/null 2>&1 && file="$(cygpath -w "$file")"
pdm_log "Setting lock rules ($BACKUP_LOCK_DAYS days on $BACKUP_PREFIX/data, snapshots, keys and config)"
wr r2 bucket lock set "$BACKUP_BUCKET" --file "$file" --force
wr r2 bucket lock list "$BACKUP_BUCKET"

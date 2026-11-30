#!/usr/bin/env bash
# Sets up the nightly backup on the server. Run from your PC: bash server/backup/run-setup.sh
# Needs the R2 bucket (server/backup/run-bucket.sh) and the R2 secrets. Makes RESTIC_PASSWORD if it is empty.
# Safe to run again.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config

KEYS=(CT_HOSTNAME POSTGRES_PORT GITEA_DB_NAME PORTAL_DB_NAME GITEA_LFS_DIR GITEA_DATA_DIR
    BACKUP_BUCKET BACKUP_PREFIX BACKUP_TIME BACKUP_KEEP_DAYS BACKUP_KEEP_MONTHS BACKUP_CHECK_PERCENT BACKUP_MAX_AGE_HOURS
    BACKUP_STAGING_DIR BACKUP_RESTORE_DIR BACKUP_PATHS BACKUP_LOCK_DAYS BACKUP_RESTORE_DAY BACKUP_RESTORE_TIME RESTIC_VERSION RESTIC_SHA256 RESTIC_GPG_FINGERPRINT)
pdm_require CT_IP CT_ADMIN_USER "${KEYS[@]}"
((BACKUP_KEEP_DAYS > BACKUP_LOCK_DAYS)) || pdm_die "BACKUP_KEEP_DAYS must be more than BACKUP_LOCK_DAYS"
export BACKUP_LOCK_TEST_PREFIX="$BACKUP_PREFIX-lock-test/"
KEYS+=(BACKUP_EXCLUDES BACKUP_LOCK_TEST_PREFIX)

pdm_ensure_secret RESTIC_PASSWORD long
SECRETS=(RESTIC_PASSWORD R2_ACCOUNT_ID R2_ACCESS_KEY_ID R2_SECRET_ACCESS_KEY)
for s in "${SECRETS[@]}"; do printf -v "$s" '%s' "$(pdm_secret "$s")"; done

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
chmod 700 "$work"
cp "$here/setup.sh" "$here/pdm-backup.sh" "$work/"
pdm_write_env "$work/env.sh" "${KEYS[@]}" "${SECRETS[@]}"

pdm_log "Running server/backup/setup.sh on $CT_HOSTNAME ($CT_IP)"
pdm_ct_run_dir "$work" setup.sh

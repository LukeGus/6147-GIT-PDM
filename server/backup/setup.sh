#!/usr/bin/env bash
# Installs restic and the nightly backup on the server. Run as root by server/backup/run-setup.sh. Safe to run again.
# Reads env.sh (config values and secrets) from its own folder, which run-setup.sh deletes afterwards.
set -euo pipefail
cd "$(dirname "$0")"
log() { printf '[ct] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root"
# shellcheck disable=SC1091
source ./env.sh

KEYS=(CT_HOSTNAME POSTGRES_PORT GITEA_DB_NAME PORTAL_DB_NAME GITEA_LFS_DIR GITEA_DATA_DIR
    BACKUP_BUCKET BACKUP_PREFIX BACKUP_TIME BACKUP_KEEP_DAYS BACKUP_KEEP_MONTHS BACKUP_CHECK_PERCENT BACKUP_MAX_AGE_HOURS
    BACKUP_STAGING_DIR BACKUP_RESTORE_DIR BACKUP_PATHS BACKUP_LOCK_TEST_PREFIX BACKUP_RESTORE_DAY BACKUP_RESTORE_TIME
    RESTIC_VERSION RESTIC_SHA256 RESTIC_GPG_FINGERPRINT
    RESTIC_PASSWORD R2_ACCOUNT_ID R2_ACCESS_KEY_ID R2_SECRET_ACCESS_KEY)
for k in "${KEYS[@]}"; do [[ -n "${!k:-}" ]] || die "$k is not set"; done
[[ "$BACKUP_TIME" =~ ^[0-2][0-9]:[0-5][0-9]$ ]] || die "BACKUP_TIME must be HH:MM"
[[ "$BACKUP_RESTORE_TIME" =~ ^[0-2][0-9]:[0-5][0-9]$ ]] || die "BACKUP_RESTORE_TIME must be HH:MM"
[[ "$BACKUP_RESTORE_DAY" =~ ^([1-9]|1[0-9]|2[0-8])$ ]] || die "BACKUP_RESTORE_DAY must be 1 to 28"

put_file() {
    local dest="$1" mode="$2" tmp
    tmp="$(mktemp)"
    cat > "$tmp"
    if [[ -f "$dest" ]] && cmp -s "$tmp" "$dest"; then rm -f "$tmp"; chmod "$mode" "$dest"; return 1; fi
    install -m "$mode" -o root -g root "$tmp" "$dest"
    rm -f "$tmp"
    log "Wrote $dest"
}

export DEBIAN_FRONTEND=noninteractive
apt-get install -y -q bzip2 gnupg jq curl postgresql-client >/dev/null

# restic, checked against the pinned SHA256 and the signed SHA256SUMS
if ! /usr/local/bin/restic version 2>/dev/null | grep -q "^restic $RESTIC_VERSION "; then
    log "Downloading restic $RESTIC_VERSION"
    tmp="$(mktemp -d)"
    trap 'rm -rf "$tmp"' EXIT
    base="https://github.com/restic/restic/releases/download/v$RESTIC_VERSION"
    name="restic_${RESTIC_VERSION}_linux_amd64.bz2"
    curl -fsSL --retry 3 -o "$tmp/$name" "$base/$name"
    curl -fsSL --retry 3 -o "$tmp/SHA256SUMS" "$base/SHA256SUMS"
    curl -fsSL --retry 3 -o "$tmp/SHA256SUMS.asc" "$base/SHA256SUMS.asc"
    got="$(sha256sum "$tmp/$name" | cut -d' ' -f1)"
    [[ "$got" == "$RESTIC_SHA256" ]] || die "restic SHA256 $got does not match RESTIC_SHA256 in config"
    grep -qx "$RESTIC_SHA256  $name" "$tmp/SHA256SUMS" || die "restic SHA256SUMS does not match config"
    export GNUPGHOME="$tmp/gnupg"
    install -d -m 700 "$GNUPGHOME"
    gpg -q --keyserver hkps://keyserver.ubuntu.com --recv-keys "$RESTIC_GPG_FINGERPRINT" 2>/dev/null ||
        gpg -q --keyserver hkps://keys.openpgp.org --recv-keys "$RESTIC_GPG_FINGERPRINT"
    gpg -q --status-fd 1 --verify "$tmp/SHA256SUMS.asc" "$tmp/SHA256SUMS" 2>/dev/null |
        grep -Eq "^\[GNUPG:\] VALIDSIG .* $RESTIC_GPG_FINGERPRINT\$" || die "restic GPG signature check failed"
    unset GNUPGHOME
    log "SHA256 and GPG signature OK"
    bunzip2 -c "$tmp/$name" > "$tmp/restic"
    install -m 755 "$tmp/restic" /usr/local/bin/restic
fi
/usr/local/bin/restic version | grep -q "^restic $RESTIC_VERSION " || die "restic version does not say $RESTIC_VERSION"

# Settings. Secrets only in the root-only restic.env.
install -d -m 700 /etc/pdm-backup /var/lib/pdm-backup /var/cache/restic
put_file /etc/pdm-backup/restic.env 600 <<EOF || true
RESTIC_REPOSITORY=$(printf '%q' "s3:https://$R2_ACCOUNT_ID.r2.cloudflarestorage.com/$BACKUP_BUCKET/$BACKUP_PREFIX")
RESTIC_PASSWORD=$(printf '%q' "$RESTIC_PASSWORD")
RESTIC_CACHE_DIR=/var/cache/restic
AWS_ACCESS_KEY_ID=$(printf '%q' "$R2_ACCESS_KEY_ID")
AWS_SECRET_ACCESS_KEY=$(printf '%q' "$R2_SECRET_ACCESS_KEY")
AWS_DEFAULT_REGION=auto
R2_ACCOUNT_ID=$(printf '%q' "$R2_ACCOUNT_ID")
EOF
put_file /etc/pdm-backup/backup.conf 644 <<EOF || true
BACKUP_HOST=$(printf '%q' "$CT_HOSTNAME")
BACKUP_BUCKET=$(printf '%q' "$BACKUP_BUCKET")
BACKUP_PREFIX=$(printf '%q' "$BACKUP_PREFIX")
BACKUP_LOCK_TEST_PREFIX=$(printf '%q' "$BACKUP_LOCK_TEST_PREFIX")
BACKUP_PATHS=$(printf '%q' "$BACKUP_PATHS")
BACKUP_EXCLUDES=$(printf '%q' "${BACKUP_EXCLUDES:-}")
BACKUP_STAGING_DIR=$(printf '%q' "$BACKUP_STAGING_DIR")
BACKUP_RESTORE_DIR=$(printf '%q' "$BACKUP_RESTORE_DIR")
BACKUP_DATABASES=$(printf '%q' "$GITEA_DB_NAME $PORTAL_DB_NAME")
BACKUP_KEEP_DAYS=$BACKUP_KEEP_DAYS
BACKUP_KEEP_MONTHS=$BACKUP_KEEP_MONTHS
BACKUP_CHECK_PERCENT=$BACKUP_CHECK_PERCENT
BACKUP_MAX_AGE_HOURS=$BACKUP_MAX_AGE_HOURS
POSTGRES_PORT=$POSTGRES_PORT
GITEA_LFS_DIR=$(printf '%q' "$GITEA_LFS_DIR")
GITEA_REPO_ROOT=$(printf '%q' "$GITEA_DATA_DIR/data/gitea-repositories")
EOF
put_file /usr/local/sbin/pdm-backup 755 < ./pdm-backup.sh || true

# Nightly backup and a monthly restore test
put_file /etc/systemd/system/pdm-backup.service 644 <<'EOF' || true
[Unit]
Description=6147 PDM nightly backup to Cloudflare R2
Wants=network-online.target
After=network-online.target postgresql.service

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/pdm-backup run
Nice=10
IOSchedulingClass=idle
EOF
put_file /etc/systemd/system/pdm-backup.timer 644 <<EOF || true
[Unit]
Description=6147 PDM nightly backup

[Timer]
OnCalendar=*-*-* $BACKUP_TIME:00
RandomizedDelaySec=10min
Persistent=true

[Install]
WantedBy=timers.target
EOF
put_file /etc/systemd/system/pdm-backup-check.service 644 <<'EOF' || true
[Unit]
Description=6147 PDM monthly backup restore test
Wants=network-online.target
After=network-online.target

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/pdm-backup check
ExecStart=/usr/local/sbin/pdm-backup lock-test
Nice=10
IOSchedulingClass=idle
EOF
put_file /etc/systemd/system/pdm-backup-check.timer 644 <<EOF || true
[Unit]
Description=6147 PDM monthly backup restore test

[Timer]
OnCalendar=*-*-$(printf '%02d' "$BACKUP_RESTORE_DAY") $BACKUP_RESTORE_TIME:00
Persistent=true

[Install]
WantedBy=timers.target
EOF
systemctl daemon-reload
systemctl enable --now pdm-backup.timer pdm-backup-check.timer >/dev/null

# Make the restic repository the first time
set -a
# shellcheck disable=SC1091
source /etc/pdm-backup/restic.env
set +a
rc=0
restic cat config >/dev/null 2>&1 || rc=$?
if ((rc == 10)); then
    log "Making the restic repository in R2 bucket $BACKUP_BUCKET"
    restic init
elif ((rc != 0)); then
    restic cat config >/dev/null || true
    die "Cannot open the backup repository (restic exit $rc). Check the R2 key and bucket"
fi
log "restic $RESTIC_VERSION and the backup timers are set up"

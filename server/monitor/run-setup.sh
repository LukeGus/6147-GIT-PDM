#!/usr/bin/env bash
# Sets up failure emails. Run from your PC: bash server/monitor/run-setup.sh
# Makes or updates three checks on Healthchecks.io (server health, nightly backup, monthly restore test),
# then installs the health check timer on the server. Needs HEALTHCHECKS_API_KEY. Safe to run again.
# The alert email is the Healthchecks.io account's email, set there.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER CT_HOSTNAME DATA_MOUNT PORTAL_URL GITEA_URL TIMEZONE BACKUP_TIME BACKUP_RESTORE_DAY \
    BACKUP_RESTORE_TIME HEALTHCHECKS_API_URL MONITOR_INTERVAL_MIN MONITOR_GRACE_MIN MONITOR_FAILS_BEFORE_ALERT \
    MONITOR_SERVICES MONITOR_DISK_MAX_PERCENT MONITOR_CERT_MIN_DAYS MONITOR_BACKUP_GRACE_HOURS MONITOR_RESTORE_GRACE_HOURS
command -v jq >/dev/null || pdm_die "jq is needed on this PC"

# hc_check <slug> <name> <desc> <extra json>: makes or updates the check and prints its ping URL.
hc_check() {
    local body
    body="$(jq -n --arg slug "$1" --arg name "$2" --arg desc "$3" --argjson extra "$4" \
        '{slug: $slug, name: $name, desc: $desc, tags: "6147-pdm", channels: "*", unique: ["slug"]} + $extra')"
    printf 'header = "X-Api-Key: %s"\n' "$(pdm_secret HEALTHCHECKS_API_KEY)" |
        curl -fsS -K - -H 'Content-Type: application/json' --data "$body" "${HEALTHCHECKS_API_URL}checks/" |
        jq -er .ping_url
}
cron_at() { local t="$1"; printf '%d %d' "$((10#${t#*:}))" "$((10#${t%%:*}))"; }

pdm_log "Making the checks on Healthchecks.io"
HC_PING_SERVER="$(hc_check 6147-pdm-server "6147 PDM server" \
    "Runs every $MONITOR_INTERVAL_MIN minutes on $CT_HOSTNAME. Fails when a service is down, a disk is full, a site does not answer or the certificate is close to running out. Silence means the server is down." \
    "$(jq -n --argjson t "$((MONITOR_INTERVAL_MIN * 60))" --argjson g "$((MONITOR_GRACE_MIN * 60))" '{timeout: $t, grace: $g}')")"
HC_PING_BACKUP="$(hc_check 6147-pdm-backup "6147 PDM nightly backup" \
    "Nightly restic backup to Cloudflare R2 at $BACKUP_TIME. See docs/RUNBOOK.md, Backups." \
    "$(jq -n --arg s "$(cron_at "$BACKUP_TIME") * * *" --arg tz "$TIMEZONE" --argjson g "$((MONITOR_BACKUP_GRACE_HOURS * 3600))" \
        '{schedule: $s, tz: $tz, grace: $g}')")"
HC_PING_RESTORE="$(hc_check 6147-pdm-restore-test "6147 PDM monthly restore test" \
    "Monthly restore test and bucket lock test on day $BACKUP_RESTORE_DAY at $BACKUP_RESTORE_TIME." \
    "$(jq -n --arg s "$(cron_at "$BACKUP_RESTORE_TIME") $BACKUP_RESTORE_DAY * *" --arg tz "$TIMEZONE" --argjson g "$((MONITOR_RESTORE_GRACE_HOURS * 3600))" \
        '{schedule: $s, tz: $tz, grace: $g}')")"
CERT_HOSTS="$(pdm_host "$PORTAL_URL") $(pdm_host "$GITEA_URL")"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
chmod 700 "$work"
cp "$here/setup.sh" "$here/pdm-health.sh" "$work/"
pdm_write_env "$work/env.sh" DATA_MOUNT PORTAL_URL GITEA_URL CERT_HOSTS MONITOR_INTERVAL_MIN MONITOR_FAILS_BEFORE_ALERT \
    MONITOR_SERVICES MONITOR_DISK_MAX_PERCENT MONITOR_CERT_MIN_DAYS HC_PING_SERVER HC_PING_BACKUP HC_PING_RESTORE

pdm_log "Running server/monitor/setup.sh on $CT_HOSTNAME ($CT_IP)"
pdm_ct_run_dir "$work" setup.sh
PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo systemctl start pdm-health.service" || pdm_log "First health check failed, see: bash server/monitor/check.sh"
pdm_log "Done. Check it with: bash server/monitor/check.sh"

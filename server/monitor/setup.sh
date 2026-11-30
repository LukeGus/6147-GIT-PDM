#!/usr/bin/env bash
# Installs the server health check and its timer. Run as root by server/monitor/run-setup.sh. Safe to run again.
# Reads env.sh (config values and ping URLs) from its own folder, which run-setup.sh deletes afterwards.
set -euo pipefail
cd "$(dirname "$0")"
log() { printf '[ct] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root"
# shellcheck disable=SC1091
source ./env.sh

KEYS=(DATA_MOUNT PORTAL_URL GITEA_URL CERT_HOSTS MONITOR_INTERVAL_MIN MONITOR_FAILS_BEFORE_ALERT MONITOR_SERVICES
    MONITOR_DISK_MAX_PERCENT MONITOR_CERT_MIN_DAYS HC_PING_SERVER HC_PING_BACKUP HC_PING_RESTORE)
for k in "${KEYS[@]}"; do [[ -n "${!k:-}" ]] || die "$k is not set"; done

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
apt-get install -y -q curl jq openssl >/dev/null

install -d -m 700 /etc/pdm-monitor /var/lib/pdm-monitor
put_file /etc/pdm-monitor/monitor.conf 644 <<EOF || true
DATA_MOUNT=$(printf '%q' "$DATA_MOUNT")
PORTAL_URL=$(printf '%q' "$PORTAL_URL")
GITEA_URL=$(printf '%q' "$GITEA_URL")
CERT_HOSTS=$(printf '%q' "$CERT_HOSTS")
MONITOR_FAILS_BEFORE_ALERT=$MONITOR_FAILS_BEFORE_ALERT
MONITOR_SERVICES=$(printf '%q' "$MONITOR_SERVICES")
MONITOR_DISK_MAX_PERCENT=$MONITOR_DISK_MAX_PERCENT
MONITOR_CERT_MIN_DAYS=$MONITOR_CERT_MIN_DAYS
EOF
# The ping URLs let anyone send fake pings, so root only. pdm-backup reads this file too.
put_file /etc/pdm-monitor/ping.env 600 <<EOF || true
HC_PING_SERVER=$(printf '%q' "$HC_PING_SERVER")
HC_PING_BACKUP=$(printf '%q' "$HC_PING_BACKUP")
HC_PING_RESTORE=$(printf '%q' "$HC_PING_RESTORE")
EOF
put_file /usr/local/sbin/pdm-health 755 < ./pdm-health.sh || true

put_file /etc/systemd/system/pdm-health.service 644 <<'EOF' || true
[Unit]
Description=6147 PDM health check
Wants=network-online.target
After=network-online.target

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/pdm-health
EOF
put_file /etc/systemd/system/pdm-health.timer 644 <<EOF || true
[Unit]
Description=6147 PDM health check every $MONITOR_INTERVAL_MIN minutes

[Timer]
OnBootSec=3min
OnUnitActiveSec=${MONITOR_INTERVAL_MIN}min

[Install]
WantedBy=timers.target
EOF
systemctl daemon-reload
systemctl enable --now pdm-health.timer >/dev/null
log "Health check timer is on (every $MONITOR_INTERVAL_MIN minutes)"

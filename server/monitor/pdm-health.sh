#!/usr/bin/env bash
# Server health check. Installed as /usr/local/sbin/pdm-health by setup.sh.
# pdm-health        check and report to Healthchecks.io (the timer runs this)
# pdm-health show   check and print the result, nothing is sent
set -uo pipefail
[[ $EUID -eq 0 ]] || { echo "Run as root (sudo pdm-health ...)" >&2; exit 2; }

# shellcheck disable=SC1091
source /etc/pdm-monitor/monitor.conf
# shellcheck disable=SC1091
source /etc/pdm-monitor/ping.env
STATE=/var/lib/pdm-monitor/fails

problems=()
bad() { problems+=("$*"); }

for s in $MONITOR_SERVICES; do
    systemctl is-active --quiet "$s" || bad "$s is not running"
done

for m in / "$DATA_MOUNT"; do
    use="$(df --output=pcent "$m" 2>/dev/null | tail -1 | tr -dc 0-9)"
    if [[ -z "$use" ]]; then bad "cannot read disk $m"; continue; fi
    ((use <= MONITOR_DISK_MAX_PERCENT)) || bad "disk $m is $use% full"
done

get() { curl -fsS --max-time 20 --retry 2 --retry-delay 5 "$1" 2>/dev/null; }
[[ "$(get "${PORTAL_URL}api/health" | jq -r .status 2>/dev/null)" == ok ]] || bad "website does not answer at ${PORTAL_URL}api/health"
get "${GITEA_URL}api/healthz" >/dev/null || bad "Gitea does not answer at ${GITEA_URL}api/healthz"

for h in $CERT_HOSTS; do
    end="$(echo | timeout 20 openssl s_client -connect 127.0.0.1:443 -servername "$h" 2>/dev/null |
        openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2)"
    if [[ -z "$end" ]]; then bad "cannot read the certificate for $h"; continue; fi
    days=$((($(date -d "$end" +%s) - $(date +%s)) / 86400))
    ((days >= MONITOR_CERT_MIN_DAYS)) || bad "certificate for $h has only $days days left"
done

report() {
    echo "Server: $(hostname)"
    if ((${#problems[@]} == 0)); then echo "All checks passed"; else printf '%s\n' "${problems[@]}"; fi
}

if [[ "${1:-}" == show ]]; then
    report
    ((${#problems[@]} == 0))
    exit
fi

ping() { report | curl -fsS --max-time 10 --retry 5 -o /dev/null --data-binary @- "$HC_PING_SERVER$1" || echo "Could not reach Healthchecks.io" >&2; }

mkdir -p "$(dirname "$STATE")"
if ((${#problems[@]} == 0)); then
    echo 0 > "$STATE"
    ping ""
    exit 0
fi
fails=$(($(cat "$STATE" 2>/dev/null || echo 0) + 1))
echo "$fails" > "$STATE"
report >&2
# One failed run is often a blip. Report only when it fails again.
((fails >= MONITOR_FAILS_BEFORE_ALERT)) && ping /fail
exit 1

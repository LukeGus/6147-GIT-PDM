#!/usr/bin/env bash
# Checks the failure emails from your PC. Run: bash server/monitor/check.sh [--test-email]
# --test-email marks the server check as failed once, so you can see the email arrive.
# The next health check (within a few minutes) marks it fine again.
set -uo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER HEALTHCHECKS_API_URL

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }
api() { printf 'header = "X-Api-Key: %s"\n' "$(pdm_secret HEALTHCHECKS_API_KEY)" | curl -fsS -K - "$@"; }

if ct "systemctl is-active --quiet pdm-health.timer"; then ok "health check timer is on"; else fail "health check timer is not on"; fi
if out="$(ct "sudo pdm-health show")"; then ok "server health: all checks pass"; else fail "server health:"; printf '      %s\n' "$out"; fi
if ct "sudo test -s /etc/pdm-monitor/ping.env"; then ok "backup reports to Healthchecks.io"; else fail "ping.env missing on the server"; fi

checks="$(api "${HEALTHCHECKS_API_URL}checks/?tag=6147-pdm")" || { fail "cannot read checks from Healthchecks.io (API key?)"; checks='{"checks":[]}'; }
for slug in 6147-pdm-server 6147-pdm-backup 6147-pdm-restore-test; do
    st="$(jq -r --arg s "$slug" '.checks[] | select(.slug == $s) | .status' <<< "$checks")"
    case "$st" in
        up | grace | started) ok "$slug is $st" ;;
        new | paused) ok "$slug is $st (no report yet)" ;;
        "") fail "$slug does not exist. Run: bash server/monitor/run-setup.sh" ;;
        *) fail "$slug is $st" ;;
    esac
done

if [[ "${1:-}" == "--test-email" ]]; then
    url="$(jq -r '.checks[] | select(.slug == "6147-pdm-server") | .ping_url' <<< "$checks")"
    if [[ -n "$url" ]] && printf 'Test from server/monitor/check.sh. Nothing is wrong.\n' | curl -fsS -o /dev/null --data-binary @- "$url/fail"; then
        ok "test failure sent. An email should arrive in a minute or two"
    else
        fail "could not send the test failure"
    fi
fi

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

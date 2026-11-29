#!/usr/bin/env bash
# Proves the server base setup works. Run from your PC: bash infra/container/check.sh [--reboot]
# --reboot restarts the server first, then runs every check.
set -uo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_HOSTNAME CT_ADMIN_USER PUBLIC_IP ADMIN_INTERFACE DATA_MOUNT DATA_BIND_DIRS TIMEZONE

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }

if [[ "${1:-}" == "--reboot" ]]; then
    pdm_log "Rebooting $CT_HOSTNAME"
    ct "sudo systemctl reboot" || true
    sleep 15
    for _ in $(seq 1 60); do ct true 2>/dev/null && break; sleep 3; done
    pdm_log "Back up: $(ct 'uptime -p')"
fi

# Login
if ct "sudo -n true"; then ok "Tailscale SSH as $CT_ADMIN_USER with sudo"; else fail "Tailscale SSH as $CT_ADMIN_USER"; fi
if [[ "$(ct hostname)" == "$CT_HOSTNAME" ]]; then ok "host name is $CT_HOSTNAME"; else fail "host name"; fi
if ct "timedatectl show -p Timezone --value" | grep -qx "$TIMEZONE"; then ok "time zone is $TIMEZONE"; else fail "time zone"; fi

# Internet and apt
if ct "sudo apt-get update -q >/dev/null"; then ok "apt-get update works"; else fail "apt-get update"; fi
if ct "curl -fsS -o /dev/null https://deb.debian.org/debian/"; then ok "server reaches the internet over HTTPS"; else fail "no internet"; fi

# Services
for s in tailscaled nftables fail2ban chrony unattended-upgrades; do
    if ct "systemctl is-active --quiet $s"; then ok "$s is running"; else fail "$s is not running"; fi
done
if ct "systemctl is-active --quiet ssh || systemctl is-active --quiet ssh.socket"; then fail "OpenSSH is running"; else ok "OpenSSH is off"; fi
if ct "chronyc tracking | grep -q 'Leap status *: Normal'"; then ok "clock is synced"; else fail "clock is not synced"; fi
for p in git git-lfs jq curl nftables locales; do
    v="$(ct "dpkg-query -W -f='\${Status} \${Version}' $p 2>/dev/null")"
    if [[ "$v" == "install ok installed "* ]]; then ok "$p ${v##* }"; else fail "$p missing"; fi
done

# Data disk
if ct "mountpoint -q $(pdm_quote "$DATA_MOUNT")"; then ok "data disk is mounted on $DATA_MOUNT"; else fail "data disk not mounted"; fi
for d in $DATA_BIND_DIRS; do
    if ct "findmnt -rn -o SOURCE $(pdm_quote "$d") | grep -qF '[$d]'"; then ok "$d is on the data disk"; else fail "$d is not on the data disk"; fi
done

# Firewall
rules="$(ct "sudo nft list chain inet pdm input")"
printf '%s\n' "$rules" | sed 's/^/      /'
if grep -q "policy drop" <<< "$rules"; then ok "inbound policy is drop"; else fail "inbound policy is not drop"; fi
if grep -qF "iifname \"$ADMIN_INTERFACE\" accept" <<< "$rules"; then ok "admin traffic only on $ADMIN_INTERFACE"; else fail "admin interface rule missing"; fi
for port in 22 3000 3001 5080 5432 2019 8443; do
    if curl -s --connect-timeout 5 -o /dev/null "telnet://$PUBLIC_IP:$port" </dev/null; then
        fail "port $port answers on $PUBLIC_IP"
    else ok "port $port is closed on $PUBLIC_IP"; fi
done

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

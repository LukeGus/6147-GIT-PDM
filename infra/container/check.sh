#!/usr/bin/env bash
# Proves the container setup works. Run from your PC: bash infra/container/check.sh [--reboot]
# --reboot restarts the container (not hera) first, then runs every check.
set -uo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_ID CT_IP CT_ADMIN_USER CT_SUBNET CT_ONBOOT CT_DNS SSH_PORT PVE_HOST

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }

if [[ "${1:-}" == "--reboot" ]]; then
    pdm_log "Rebooting CT $CT_ID from inside"
    ct "sudo systemctl reboot" || true
    sleep 5
    for _ in $(seq 1 60); do ct true 2>/dev/null && break; sleep 2; done
    pdm_log "Back up: $(ct 'uptime -p')"
fi

# SSH
if ct true; then ok "SSH as $CT_ADMIN_USER with the key"; else fail "SSH as $CT_ADMIN_USER"; fi
if PDM_CT_USER=root pdm_ssh_ct true 2>/dev/null; then fail "root can log in"; else ok "root login refused"; fi
out="$(ct 'sudo sshd -T' | awk '/^(passwordauthentication|kbdinteractiveauthentication|pubkeyauthentication) / {print}' | sort)"
if [[ "$out" == $'kbdinteractiveauthentication no\npasswordauthentication no\npubkeyauthentication yes' ]]; then ok "server only offers key login"; else fail "password login settings"; fi

# Internet and apt
if ct "sudo apt-get update -q >/dev/null"; then ok "apt-get update works"; else fail "apt-get update"; fi
if ct "curl -fsS -o /dev/null https://deb.debian.org/debian/"; then ok "CT reaches the internet over HTTPS"; else fail "no internet"; fi

# Services
for s in ssh nftables fail2ban chrony unattended-upgrades; do
    if ct "systemctl is-active --quiet $s"; then ok "$s is running"; else fail "$s is not running"; fi
done
if ct "systemctl is-enabled --quiet ssh.socket"; then fail "ssh.socket is enabled"; else ok "ssh.socket is off"; fi
if ct "sudo fail2ban-client status sshd >/dev/null"; then ok "fail2ban sshd jail is on"; else fail "fail2ban sshd jail"; fi
for p in git git-lfs jq curl nftables locales; do
    v="$(ct "dpkg-query -W -f='\${Status} \${Version}' $p 2>/dev/null")"
    if [[ "$v" == "install ok installed "* ]]; then ok "$p ${v##* }"; else fail "$p missing"; fi
done
onboot="$(pdm_ssh_hera "pct config $CT_ID" | awk '/^onboot:/ {print $2}')"
if [[ "$onboot" == "$CT_ONBOOT" ]]; then ok "CT onboot matches config"; else fail "CT onboot differs from config"; fi

# Firewall
rules="$(ct "sudo nft list chain inet filter input")"
printf '%s\n' "$rules" | sed 's/^/      /'
if grep -q "policy drop" <<< "$rules"; then ok "inbound policy is drop"; else fail "inbound policy is not drop"; fi
if grep -q "ip saddr $CT_SUBNET tcp dport" <<< "$rules"; then ok "ports only open to $CT_SUBNET"; else fail "subnet rule missing"; fi

# From hera, send to port 22 with a source address outside the subnet. It must get no answer.
dropped() { ct "sudo nft -j list chain inet filter input" | jq '[.nftables[].rule? | select(.comment=="dropped") | .expr[] | .counter? | select(.) | .packets] | add'; }
before="$(dropped)"
probe="$(pdm_quote "${CT_DNS%% *}")"
outside="$(pdm_ssh_hera "ip -4 -o route get $probe | sed -n 's/.* src \([0-9.]*\).*/\1/p'")"
for src in "$outside" "$PVE_HOST"; do
    rc="$(pdm_ssh_hera "curl -s --interface $src --connect-timeout 5 -o /dev/null telnet://$CT_IP:$SSH_PORT </dev/null; echo \$?")"
    if [[ "$rc" == "28" ]]; then ok "port $SSH_PORT from $src gets no answer (timed out)"; else fail "port $SSH_PORT from $src: curl exit $rc"; fi
done
after="$(dropped)"
if (( after > before )); then ok "drop counter went up ($before to $after)"; else fail "drop counter did not move"; fi
banner="$(pdm_ssh_hera "timeout 5 bash -c 'exec 3<>/dev/tcp/$CT_IP/$SSH_PORT; head -c 7 <&3'")"
if [[ "$banner" == "SSH-2.0" ]]; then ok "port $SSH_PORT from inside the subnet answers"; else fail "port $SSH_PORT from the subnet: '$banner'"; fi

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

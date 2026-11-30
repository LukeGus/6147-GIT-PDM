#!/usr/bin/env bash
# Checks the Cloudflare setup from your PC. Run: bash server/cloudflare/check.sh
# With CLOUDFLARE_PROXY=true: both sites answer through Cloudflare, the server does not answer directly, Gitea sees
# the real client IP, a fail2ban ban reaches Cloudflare, and the origin certificate is not close to running out.
set -uo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CLOUDFLARE_PROXY GITEA_URL PORTAL_URL PUBLIC_IP CT_ADMIN_USER

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }
on="$CLOUDFLARE_PROXY"

for url in "$GITEA_URL" "$PORTAL_URL"; do
    h="$(pdm_host "$url")"
    hdrs="$(curl -sS -o /dev/null -D - --max-time 20 "$url" | tr -d '\r')"
    if [[ "$on" == true ]]; then
        if grep -qi '^cf-ray:' <<< "$hdrs"; then ok "$h answers through Cloudflare"; else fail "$h does not go through Cloudflare"; fi
    else
        if grep -qi '^cf-ray:' <<< "$hdrs"; then fail "$h still goes through Cloudflare"; else ok "$h answers directly"; fi
    fi
    code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 20 "http://$h/")"
    if [[ "$code" == 308 || "$code" == 301 ]]; then ok "http goes to https on $h ($code)"; else fail "http on $h gave $code"; fi
    # Days left on the server's own certificate (Let's Encrypt, renewed by Caddy over plain http).
    end="$(ct "echo | openssl s_client -connect 127.0.0.1:443 -servername $(pdm_quote "$h") 2>/dev/null | openssl x509 -noout -enddate" | cut -d= -f2)"
    days=$(( ($(date -d "$end" +%s) - $(date +%s)) / 86400 ))
    if ((days >= 20)); then ok "origin certificate for $h has $days days left"; else fail "origin certificate for $h has only $days days left (renewal problem?)"; fi
done

if [[ "$on" == true ]]; then
    for port in 80 443; do
        if curl -s --connect-timeout 5 -o /dev/null "telnet://$PUBLIC_IP:$port" </dev/null; then fail "port $port answers on $PUBLIC_IP directly"
        else ok "port $port is closed to everyone but Cloudflare"; fi
    done

    # The server signs in to itself through Cloudflare with a made up user. Gitea must log the server's public IP,
    # not a Cloudflare one. Website sign ins are what Gitea logs and fail2ban reads.
    probe="no-such-user-$(date +%s)"
    ct "curl -s -o /dev/null -H $(pdm_quote "Origin: ${GITEA_URL%/}") --data-urlencode user_name=$probe --data-urlencode password=x $(pdm_quote "${GITEA_URL}user/login")"
    sleep 2
    if ct "sudo journalctl -u gitea --since '-2min' --no-pager -o cat" | grep -F "$probe" | grep -qF "from $PUBLIC_IP:"; then
        ok "Gitea sees the real client IP, not Cloudflare's"
    else fail "Gitea does not log the real client IP"; fi

    if ct "sudo fail2ban-client get pdm-gitea actions" | grep -q pdm-cloudflare; then ok "fail2ban bans at Cloudflare"; else fail "fail2ban action is not pdm-cloudflare"; fi
    # 192.0.2.10 is a documentation address, so banning it harms nobody.
    test_ip=192.0.2.10
    rules() { ct "sudo bash -c $(pdm_quote "curl -sS -G -H @/etc/fail2ban/pdm-cloudflare.hdr --data-urlencode configuration.value=$test_ip https://api.cloudflare.com/client/v4/zones/\$(sed -n 's/.*cfzone=\([0-9a-f]*\).*/\1/p' /etc/fail2ban/jail.d/pdm-gitea.conf)/firewall/access_rules/rules")" | jq -r '.result | length'; }
    ct "sudo fail2ban-client set pdm-gitea banip $test_ip" >/dev/null
    sleep 3
    if [[ "$(rules)" == 1 ]]; then ok "a ban shows up in Cloudflare"; else fail "the ban did not reach Cloudflare"; fi
    ct "sudo fail2ban-client set pdm-gitea unbanip $test_ip" >/dev/null
    sleep 3
    if [[ "$(rules)" == 0 ]]; then ok "an unban removes it from Cloudflare"; else fail "the unban did not reach Cloudflare"; fi
fi

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

#!/usr/bin/env bash
# Puts both sites behind the Cloudflare proxy, or takes them out again. Run from your PC: bash server/cloudflare/run-setup.sh
# Follows CLOUDFLARE_PROXY in config. Safe to run again. Needs CLOUDFLARE_API_TOKEN (zone: Zone Read, DNS Edit,
# Zone Settings Edit) and, for fail2ban on the server, CLOUDFLARE_F2B_TOKEN (zone: Firewall Services Edit).
# The order matters, so nobody is cut off halfway:
#   on:  Cloudflare settings, orange cloud, wait for DNS, Caddy and fail2ban, then close the firewall to all but Cloudflare
#   off: open the firewall, Caddy and fail2ban, then gray cloud
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config
pdm_require CLOUDFLARE_ZONE CLOUDFLARE_PROXY GITEA_URL PORTAL_URL PUBLIC_IP
[[ "$CLOUDFLARE_PROXY" == true || "$CLOUDFLARE_PROXY" == false ]] || pdm_die "CLOUDFLARE_PROXY must be true or false"
on="$CLOUDFLARE_PROXY"
hosts=("$(pdm_host "$GITEA_URL")" "$(pdm_host "$PORTAL_URL")")

zone="$(pdm_cf_zone_id)"
[[ -n "$zone" ]] || pdm_die "Cloudflare zone $CLOUDFLARE_ZONE not found. Check that the token covers it."

set_setting() {
    pdm_cf PATCH "/zones/$zone/settings/$1" "$(jq -cn --arg v "$2" '{value: $v}')"
    pdm_log "Cloudflare $1 = $2"
}

set_dns() {
    local host="$1" proxied="$2" id body
    pdm_cf GET "/zones/$zone/dns_records?type=A&name=$host"
    id="$(jq -r '.result[0].id // empty' <<< "$CF_BODY" | tr -d '\r')"
    body="$(jq -cn --arg n "$host" --arg ip "$PUBLIC_IP" --argjson p "$proxied" '{type: "A", name: $n, content: $ip, proxied: $p, ttl: 1}')"
    if [[ -n "$id" ]]; then pdm_cf PATCH "/zones/$zone/dns_records/$id" "$body"; else pdm_cf POST "/zones/$zone/dns_records" "$body"; fi
    pdm_log "DNS $host -> $PUBLIC_IP, proxied $proxied"
}

# Asks Cloudflare's public resolver, so the PC's own DNS cache does not get in the way.
dns_is_proxied() {
    local a
    a="$(curl -fsS -H 'accept: application/dns-json' "https://1.1.1.1/dns-query?name=$1&type=A" | jq -r '.Answer[]? | select(.type == 1) | .data' | tr -d '\r')"
    [[ -n "$a" ]] && ! grep -qx "$PUBLIC_IP" <<< "$a"
}

wait_dns() {
    local host want="$1"
    for host in "${hosts[@]}"; do
        for _ in $(seq 1 60); do
            if [[ "$want" == true ]] && dns_is_proxied "$host"; then break; fi
            if [[ "$want" == false ]] && ! dns_is_proxied "$host"; then break; fi
            sleep 5
        done
        if [[ "$want" == true ]]; then dns_is_proxied "$host" || pdm_die "$host does not point at Cloudflare yet"
        else ! dns_is_proxied "$host" || pdm_die "$host still points at Cloudflare"; fi
        pdm_log "DNS for $host is $([[ "$want" == true ]] && echo proxied || echo direct)"
    done
    # Give other resolvers time to pick up the change (records are proxied with automatic TTL 300).
    pdm_log "Waiting 5 minutes for DNS caches"
    sleep 300
}

if [[ "$on" == true ]]; then
    # Full (strict): Cloudflare checks the server's own Let's Encrypt certificate.
    set_setting ssl strict
    set_setting min_tls_version 1.2
    # Caddy sends http to https itself. Cloudflare must pass plain http through, so Let's Encrypt can renew.
    set_setting always_use_https off
    for h in "${hosts[@]}"; do set_dns "$h" true; done
    wait_dns true
    bash "$PDM_ROOT/server/gitea/run-setup.sh"
    bash "$PDM_ROOT/infra/container/run-base.sh"
else
    bash "$PDM_ROOT/infra/container/run-base.sh"
    bash "$PDM_ROOT/server/gitea/run-setup.sh"
    for h in "${hosts[@]}"; do set_dns "$h" false; done
    wait_dns false
fi
bash "$here/check.sh"

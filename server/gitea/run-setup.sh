#!/usr/bin/env bash
# Installs PostgreSQL, Gitea and Caddy on the server. Run from your PC: bash server/gitea/run-setup.sh
# Safe to run again. Makes any missing passwords and keys in the secrets file first.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config

KEYS=(GITEA_URL GITEA_VERSION GITEA_SHA256 GITEA_GPG_FINGERPRINT CADDY_VERSION CADDY_GPG_FINGERPRINT
    POSTGRES_MAJOR POSTGRES_PORT GITEA_USER GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_LFS_DIR GITEA_INTERNAL_PORT
    GITEA_DB_NAME GITEA_DB_USER PORTAL_DB_NAME PORTAL_DB_USER VAULT_BRANCH
    WEBHOOK_ALLOWED_HOSTS PG_SHARED_BUFFERS_MB PG_EFFECTIVE_CACHE_MB PG_WORK_MEM_MB PG_MAINT_WORK_MEM_MB
    PG_MAX_CONNECTIONS PORTAL_INTERNAL_PORT PORTAL_MAX_CHECKIN_MB PORTAL_TEST_DB_NAME PORTAL_TEST_DB_USER PORTAL_WEB_DIR
    GITEA_MIN_PASSWORD_LENGTH)
pdm_require CT_IP CT_ADMIN_USER "${KEYS[@]}"
KEYS+=(ADDIN_UPDATE_DIR CADDY_ADMIN_PORT)
pdm_require ADDIN_UPDATE_DIR CADDY_ADMIN_PORT
# Host names Caddy gets certificates for, taken from the URLs.
GITEA_HOST="${GITEA_URL#https://}"; GITEA_HOST="${GITEA_HOST%%/*}"
PORTAL_HOST="${PORTAL_URL#https://}"; PORTAL_HOST="${PORTAL_HOST%%/*}"
KEYS+=(GITEA_HOST PORTAL_HOST CADDY_PROXY_LINES CADDY_TLS)
# Behind Cloudflare, Caddy takes the client IP from CF-Connecting-IP, but only from Cloudflare's own ranges.
# shellcheck disable=SC2034 # sent to the server by name
CADDY_PROXY_LINES="# No Cloudflare proxy"
CADDY_TLS="# Let's Encrypt certificate, automatic"
CLOUDFLARE_ZONE_ID="" CLOUDFLARE_F2B_TOKEN=""
if [[ "${CLOUDFLARE_PROXY:-false}" == true ]]; then
    pdm_require CLOUDFLARE_ZONE
    # shellcheck disable=SC2034
    CADDY_PROXY_LINES="trusted_proxies static $(pdm_cloudflare_ips)"$'\n\t\t'"client_ip_headers CF-Connecting-IP"
    pdm_require CADDY_ORIGIN_DIR
    bash "$here/../cloudflare/origin-cert.sh"
    # shellcheck disable=SC2034
    CADDY_TLS="tls $CADDY_ORIGIN_DIR/cert.pem $CADDY_ORIGIN_DIR/key.pem"
    CLOUDFLARE_ZONE_ID="$(pdm_cf_zone_id)"
    [[ -n "$CLOUDFLARE_ZONE_ID" ]] || pdm_die "Cloudflare zone $CLOUDFLARE_ZONE not found"
    # shellcheck disable=SC2034
    CLOUDFLARE_F2B_TOKEN="$(pdm_secret CLOUDFLARE_F2B_TOKEN)"
fi

pdm_ensure_secret GITEA_DB_PASSWORD
pdm_ensure_secret PORTAL_DB_PASSWORD
pdm_ensure_secret PORTAL_TEST_DB_PASSWORD
pdm_ensure_secret GITEA_SECRET_KEY long
pdm_ensure_secret GITEA_INTERNAL_TOKEN long
pdm_ensure_secret GITEA_LFS_JWT_SECRET jwt
pdm_ensure_secret GITEA_OAUTH2_JWT_SECRET jwt
for s in GITEA_DB_PASSWORD PORTAL_DB_PASSWORD PORTAL_TEST_DB_PASSWORD GITEA_SECRET_KEY GITEA_INTERNAL_TOKEN GITEA_LFS_JWT_SECRET GITEA_OAUTH2_JWT_SECRET; do
    printf -v "$s" '%s' "$(pdm_secret "$s")"
done

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
chmod 700 "$work"
cp "$here/setup.sh" "$here/app.ini.template" "$here/Caddyfile.template" "$here/gitea.service.template" \
    "$here/postgres.conf.template" "$work/"
pdm_write_env "$work/env.sh" "${KEYS[@]}" GITEA_DB_PASSWORD PORTAL_DB_PASSWORD PORTAL_TEST_DB_PASSWORD GITEA_SECRET_KEY \
    GITEA_INTERNAL_TOKEN GITEA_LFS_JWT_SECRET GITEA_OAUTH2_JWT_SECRET CLOUDFLARE_ZONE_ID CLOUDFLARE_F2B_TOKEN

pdm_log "Running server/gitea/setup.sh on $CT_HOSTNAME ($CT_IP)"
pdm_ct_run_dir "$work" setup.sh

#!/usr/bin/env bash
# Sets up what the portal needs in Gitea. Run from your PC after server/gitea/admin-setup.sh:
#   bash portal/api/gitea-setup.sh
# Makes the pdm-portal service account and its token, the two OAuth2 apps (portal web, add-in) and the push
# webhooks. Safe to run again: it only changes what differs, and the OAuth secret only changes if it was lost.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER GITEA_URL GITEA_USER GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_ORG VAULT_REPO VAULT_BRANCH \
    PORTAL_GITEA_USER PORTAL_URL ADDIN_OAUTH_REDIRECT PORTAL_INTERNAL_PORT PORTAL_TEST_REPO \
    PORTAL_OAUTH_APP_NAME ADDIN_OAUTH_APP_NAME
trap gitea_auth_clear EXIT

SCOPES="write:admin,write:organization,write:repository,write:user"
WEBHOOK_URL="http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/hooks/gitea"

pdm_ensure_secret WEBHOOK_SECRET long
pdm_ensure_secret HOOK_SHARED_SECRET long
admin_token="$(pdm_secret GITEA_ADMIN_TOKEN)"

# Service account: site admin, so it can break locks, make tags and (in G6) manage users.
if ! gitea_user_exists "$PORTAL_GITEA_USER"; then
    pdm_log "Creating Gitea user $PORTAL_GITEA_USER"
    gitea_cli admin user create --username "$PORTAL_GITEA_USER" --email "$PORTAL_GITEA_USER@pdm.invalid" \
        --random-password --must-change-password=false --admin >/dev/null
fi
gitea_auth_token "$admin_token"
gitea_api_ok PATCH "/admin/users/$PORTAL_GITEA_USER" "$(jq -n --arg n "$PORTAL_GITEA_USER" \
    '{login_name: $n, source_id: 0, admin: true, restricted: false, must_change_password: false, full_name: "6147 Portal"}')"

token_ok() {
    gitea_auth_token "$1"
    gitea_api GET /user
    [[ "$API_CODE" == 200 && "$(jq -r .login <<< "$API_BODY")" == "$PORTAL_GITEA_USER" ]]
}
token=""
if pdm_secret_defined PORTAL_GITEA_TOKEN && token="$(pdm_secret PORTAL_GITEA_TOKEN 2>/dev/null)" && token_ok "$token"; then
    pdm_log "Saved portal token works"
else
    pdm_log "Making a new token for $PORTAL_GITEA_USER"
    token="$(gitea_cli admin user generate-access-token --username "$PORTAL_GITEA_USER" \
        --token-name "pdm-portal-$(date +%Y%m%d-%H%M%S)" --scopes "$SCOPES" --raw | tr -d '\r\n')"
    [[ -n "$token" ]] && token_ok "$token" || pdm_die "The new portal token does not work"
    pdm_set_secret PORTAL_GITEA_TOKEN "$token"
    pdm_log "Saved PORTAL_GITEA_TOKEN. Copy it to your password manager."
fi
gitea_auth_token "$token"

# OAuth2 apps, owned by the service account.
# ensure_app NAME CONFIDENTIAL REDIRECT [SECRET_NAME]. Prints the client id.
ensure_app() {
    local name="$1" conf="$2" redirect="$3" secret_name="${4:-}" body id want have
    body="$(jq -n --arg n "$name" --argjson c "$conf" --arg r "$redirect" \
        '{name: $n, confidential_client: $c, redirect_uris: [$r], skip_secondary_authorization: true}')"
    gitea_api_ok GET "/user/applications/oauth2?limit=50"
    id="$(jq -r --arg n "$name" '.[] | select(.name == $n) | .id' <<< "$API_BODY" | head -1)"
    if [[ -z "$id" ]]; then
        gitea_api_ok POST /user/applications/oauth2 "$body"
        pdm_log "Created OAuth2 app $name"
    else
        want="$(jq -S '{confidential_client, redirect_uris, skip_secondary_authorization}' <<< "$body")"
        have="$(jq -S --arg n "$name" '.[] | select(.name == $n) | {confidential_client, redirect_uris, skip_secondary_authorization}' \
            <<< "$API_BODY")"
        if [[ "$want" == "$have" ]] && { [[ -z "$secret_name" ]] || (pdm_secret "$secret_name") >/dev/null 2>&1; }; then
            jq -r --arg n "$name" '.[] | select(.name == $n) | .client_id' <<< "$API_BODY" | head -1
            return 0
        fi
        # Changing an app gives it a new client secret.
        gitea_api_ok PATCH "/user/applications/oauth2/$id" "$body"
        pdm_log "Updated OAuth2 app $name"
    fi
    if [[ -n "$secret_name" ]]; then
        pdm_set_secret "$secret_name" "$(jq -r .client_secret <<< "$API_BODY")"
        pdm_log "Saved $secret_name. Copy it to your password manager."
    fi
    jq -r .client_id <<< "$API_BODY"
}
portal_id="$(ensure_app "$PORTAL_OAUTH_APP_NAME" true "${PORTAL_URL}api/auth/callback" PORTAL_OAUTH_CLIENT_SECRET)"
addin_id="$(ensure_app "$ADDIN_OAUTH_APP_NAME" false "$ADDIN_OAUTH_REDIRECT")"
pdm_log "OAuth2 client ids: portal $portal_id, add-in $addin_id"

# Push webhooks to the portal on the vault and (if it exists) the portal test repo.
ensure_webhook() {
    local repo="$1" body id
    gitea_api GET "/repos/$GITEA_ORG/$repo"
    [[ "$API_CODE" == 200 ]] || { pdm_log "Repo $repo not found, no webhook"; return 0; }
    body="$(SECRET="$(pdm_secret WEBHOOK_SECRET)" jq -n --arg u "$WEBHOOK_URL" --arg b "$VAULT_BRANCH" \
        '{type: "gitea", active: true, events: ["push"], branch_filter: $b,
          config: {url: $u, content_type: "json", http_method: "post", secret: env.SECRET}}')"
    gitea_api_ok GET "/repos/$GITEA_ORG/$repo/hooks?limit=50"
    id="$(jq -r --arg u "$WEBHOOK_URL" '.[] | select(.config.url == $u) | .id' <<< "$API_BODY" | head -1)"
    if [[ -z "$id" ]]; then
        gitea_api_ok POST "/repos/$GITEA_ORG/$repo/hooks" "$body"
        pdm_log "Added the portal webhook to $GITEA_ORG/$repo"
    else
        gitea_api_ok PATCH "/repos/$GITEA_ORG/$repo/hooks/$id" "$(jq 'del(.type)' <<< "$body")"
    fi
}
ensure_webhook "$VAULT_REPO"
ensure_webhook "$PORTAL_TEST_REPO"

pdm_log "Updating the server hook settings (release check)"
bash "$PDM_ROOT/server/hooks/install-hook.sh" "$VAULT_REPO"
pdm_log "Done"

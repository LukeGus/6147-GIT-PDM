#!/usr/bin/env bash
# Sets up Gitea accounts, the org, teams, the vault repo and its branch protection. Run from your PC after run-setup.sh:
#   bash server/gitea/admin-setup.sh
# Safe to run again. Makes missing passwords and tokens and saves them in the secrets file.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER GITEA_URL GITEA_USER GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_ADMIN_USER GITEA_ADMIN_EMAIL \
    GITEA_ORG GITEA_TEAM_ALL GITEA_TEAM_ADMINS VAULT_REPO VAULT_BRANCH GITEA_BOT_USER GITEA_TEST_USER_A GITEA_TEST_USER_B \
    PORTAL_E2E_USER
rotate_admin=false
if [[ "${1:-}" == --rotate-admin-token && $# == 1 ]]; then
    rotate_admin=true
elif (($#)); then
    pdm_die "Usage: admin-setup.sh [--rotate-admin-token]"
fi
admin_token_previous=""
restore_admin_token=false
cleanup() {
    local status=$?
    if [[ "$restore_admin_token" == true && -n "$admin_token_previous" ]]; then
        pdm_set_secret GITEA_ADMIN_TOKEN "$admin_token_previous"
        pdm_log "Kept the previous admin token because setup did not finish."
    fi
    gitea_auth_clear
    return "$status"
}
trap cleanup EXIT

pdm_ensure_secret GITEA_ADMIN_PASSWORD
pdm_ensure_secret GITEA_TEST_A_PASSWORD
pdm_ensure_secret GITEA_TEST_B_PASSWORD
pdm_ensure_secret PORTAL_E2E_PASSWORD

# Makes a Gitea account with a random password if it is missing. The real password is set later through the API.
ensure_user() {
    local name="$1" admin="$2"
    gitea_user_exists "$name" && return 0
    pdm_log "Creating Gitea user $name"
    local flags=(admin user create --username "$name" --email "$name@pdm.invalid" --random-password
        --must-change-password=false)
    [[ "$name" == "$GITEA_ADMIN_USER" ]] && flags[6]="$GITEA_ADMIN_EMAIL"
    [[ "$admin" == "admin" ]] && flags+=(--admin)
    gitea_cli "${flags[@]}" >/dev/null
}

ensure_user "$GITEA_ADMIN_USER" admin
ensure_user "$GITEA_BOT_USER" user
ensure_user "$GITEA_TEST_USER_A" user
ensure_user "$GITEA_TEST_USER_B" user
ensure_user "$PORTAL_E2E_USER" user

# Admin token: keep the saved one if it still works, else make a new one with the CLI.
token_ok() {
    gitea_auth_token "$1"
    gitea_api GET /user
    [[ "$API_CODE" == 200 && "$(jq -r .login <<< "$API_BODY")" == "$GITEA_ADMIN_USER" ]]
}
admin_token=""
if pdm_secret_defined GITEA_ADMIN_TOKEN && admin_token="$(pdm_secret GITEA_ADMIN_TOKEN 2>/dev/null)" && token_ok "$admin_token"; then
    if [[ "$rotate_admin" == true ]]; then admin_token_previous="$admin_token"; admin_token=""; fi
else
    admin_token=""
fi
if [[ -n "$admin_token" ]]; then
    pdm_log "Saved admin token works"
else
    pdm_log "Making a new admin API token"
    admin_token="$(gitea_cli admin user generate-access-token --username "$GITEA_ADMIN_USER" \
        --token-name "pdm-setup-$(date +%Y%m%d-%H%M%S)" \
        --scopes write:admin,write:organization,write:repository,read:user --raw | tr -d '\r\n')"
    [[ -n "$admin_token" ]] && token_ok "$admin_token" || pdm_die "The new admin token does not work"
    pdm_set_secret GITEA_ADMIN_TOKEN "$admin_token"
    restore_admin_token=true
fi
gitea_auth_token "$admin_token"

# Passwords from the secrets file. Bot and test users are restricted: they only see repos they are added to.
set_user() {
    local name="$1" pw="$2" admin="$3" restricted="$4"
    local body
    body="$(PW="$pw" jq -n --arg n "$name" --argjson a "$admin" --argjson r "$restricted" \
        '{login_name: $n, source_id: 0, must_change_password: false, admin: $a, restricted: $r}
         + (if env.PW == "" then {} else {password: env.PW} end)')"
    gitea_api_ok PATCH "/admin/users/$name" "$body"
}
set_user "$GITEA_ADMIN_USER" "$(pdm_secret GITEA_ADMIN_PASSWORD)" true false
set_user "$GITEA_BOT_USER" "" false true
set_user "$GITEA_TEST_USER_A" "$(pdm_secret GITEA_TEST_A_PASSWORD)" false true
set_user "$GITEA_TEST_USER_B" "$(pdm_secret GITEA_TEST_B_PASSWORD)" false true
# The Playwright tests sign in as this normal team member (G6).
set_user "$PORTAL_E2E_USER" "$(pdm_secret PORTAL_E2E_PASSWORD)" false false
gitea_api_ok PATCH "/admin/users/$PORTAL_E2E_USER" "$(jq -n --arg n "$PORTAL_E2E_USER" \
    '{login_name: $n, source_id: 0, full_name: "Test Student"}')"
pdm_log "Users and passwords set"

# Organization
gitea_api GET "/orgs/$GITEA_ORG"
if [[ "$API_CODE" == 404 ]]; then
    gitea_api_ok POST /orgs "$(jq -n --arg o "$GITEA_ORG" '{username: $o, full_name: "FRC Team 6147", visibility: "private", repo_admin_change_team_access: false}')"
    pdm_log "Created org $GITEA_ORG"
fi
gitea_api_ok PATCH "/orgs/$GITEA_ORG" '{"visibility": "private", "repo_admin_change_team_access": false}'

# Teams. Team can do daily work on code and releases. Admins have admin rights on every repo.
ensure_team() {
    local name="$1" body="$2" id
    gitea_api_ok GET "/orgs/$GITEA_ORG/teams?limit=50"
    id="$(jq -r --arg n "$name" '.[] | select(.name == $n) | .id' <<< "$API_BODY")"
    if [[ -z "$id" ]]; then
        gitea_api_ok POST "/orgs/$GITEA_ORG/teams" "$(jq --arg n "$name" '. + {name: $n}' <<< "$body")"
        id="$(jq -r .id <<< "$API_BODY")"
        pdm_log "Created team $name"
    else
        gitea_api_ok PATCH "/teams/$id" "$(jq --arg n "$name" '. + {name: $n}' <<< "$body")"
    fi
    printf '%s' "$id"
}
team_id="$(ensure_team "$GITEA_TEAM_ALL" '{"description": "Everyone on the team", "permission": "write",
  "includes_all_repositories": true, "can_create_org_repo": false,
  "units_map": {"repo.code": "write", "repo.releases": "write", "repo.issues": "read", "repo.pulls": "read",
    "repo.wiki": "read", "repo.projects": "read", "repo.packages": "read", "repo.actions": "read",
    "repo.ext_issues": "none", "repo.ext_wiki": "none"}}')"
admins_id="$(ensure_team "$GITEA_TEAM_ADMINS" '{"description": "Can break locks and delete for good", "permission": "admin",
  "includes_all_repositories": true, "can_create_org_repo": true,
  "units_map": {"repo.code": "admin", "repo.releases": "admin", "repo.issues": "admin", "repo.pulls": "admin",
    "repo.wiki": "admin", "repo.projects": "admin", "repo.packages": "admin", "repo.actions": "admin",
    "repo.ext_issues": "admin", "repo.ext_wiki": "admin"}}')"
gitea_api_ok PUT "/teams/$admins_id/members/$GITEA_ADMIN_USER"
gitea_api_ok PUT "/teams/$team_id/members/$PORTAL_E2E_USER"

# Vault repo: private, empty until G4 seeds it.
gitea_api GET "/repos/$GITEA_ORG/$VAULT_REPO"
if [[ "$API_CODE" == 404 ]]; then
    gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$VAULT_REPO" --arg b "$VAULT_BRANCH" \
        '{name: $r, description: "6147 CAD vault", private: true, auto_init: false, default_branch: $b}')"
    pdm_log "Created repo $GITEA_ORG/$VAULT_REPO"
fi
gitea_api_ok PATCH "/repos/$GITEA_ORG/$VAULT_REPO" "$(jq -n --arg b "$VAULT_BRANCH" '{private: true,
    default_branch: $b, has_wiki: false, has_projects: false, has_packages: false, has_actions: false,
    has_issues: false, has_pull_requests: false, has_releases: true}')"

# Branch protection on main: anyone with write may push, nobody may force push. Protected branches cannot be deleted.
rule="$(jq -n --arg b "$VAULT_BRANCH" '{rule_name: $b, branch_name: $b, enable_push: true, enable_push_whitelist: false,
    enable_force_push: false, enable_force_push_allowlist: false, enable_bypass_allowlist: false,
    enable_status_check: false, required_approvals: 0}')"
gitea_api GET "/repos/$GITEA_ORG/$VAULT_REPO/branch_protections/$VAULT_BRANCH"
if [[ "$API_CODE" == 404 ]]; then
    gitea_api_ok POST "/repos/$GITEA_ORG/$VAULT_REPO/branch_protections" "$rule"
    pdm_log "Protected branch $VAULT_BRANCH"
else
    gitea_api_ok PATCH "/repos/$GITEA_ORG/$VAULT_REPO/branch_protections/$VAULT_BRANCH" "$rule"
fi

# Bot: read access to the vault, and a read only token for the server hook.
gitea_api_ok PUT "/repos/$GITEA_ORG/$VAULT_REPO/collaborators/$GITEA_BOT_USER" '{"permission": "read"}'
bot_ok() {
    gitea_auth_token "$1"
    gitea_api GET "/repos/$GITEA_ORG/$VAULT_REPO"
    local code="$API_CODE"
    gitea_auth_token "$admin_token"
    [[ "$code" == 200 ]]
}
bot_token=""
if pdm_secret_defined GITEA_BOT_TOKEN && bot_token="$(pdm_secret GITEA_BOT_TOKEN 2>/dev/null)" && bot_ok "$bot_token"; then
    pdm_log "Saved bot token works"
else
    pdm_log "Making a new read only token for $GITEA_BOT_USER"
    bot_token="$(gitea_cli admin user generate-access-token --username "$GITEA_BOT_USER" \
        --token-name "pdm-hook-$(date +%Y%m%d-%H%M%S)" --scopes read:repository --raw | tr -d '\r\n')"
    [[ -n "$bot_token" ]] && bot_ok "$bot_token" || pdm_die "The new bot token does not work"
    pdm_set_secret GITEA_BOT_TOKEN "$bot_token"
    pdm_log "Saved GITEA_BOT_TOKEN. Copy it to your password manager."
fi

# Portal service account, OAuth apps, webhooks and the server hook (it needs the portal's hook secret).
bash "$PDM_ROOT/portal/api/gitea-setup.sh"

if [[ "$restore_admin_token" == true ]]; then
    restore_admin_token=false
    pdm_log "Saved GITEA_ADMIN_TOKEN. Copy it to your password manager."
fi

# List tokens with the password after setup has proved the saved token works.
gitea_auth_basic "$GITEA_ADMIN_USER" "$(pdm_secret GITEA_ADMIN_PASSWORD)"
gitea_api_ok GET "/users/$GITEA_ADMIN_USER/tokens?limit=50"
last8="${admin_token: -8}"
while IFS=$'\t' read -r id name tail; do
    [[ "$name" == pdm-setup-* && "$tail" != "$last8" ]] || continue
    gitea_api_ok DELETE "/users/$GITEA_ADMIN_USER/tokens/$id"
    pdm_log "Deleted old token $name"
done < <(jq -r '.[] | [.id, .name, .token_last_eight] | @tsv' <<< "$API_BODY" | tr -d '\r')

# Test accounts stay blocked except while a test runs.
[[ -n "${PDM_TEST_ACCOUNTS_ON:-}" ]] || bash "$PDM_ROOT/scripts/test-accounts.sh" off

pdm_log "Done. Gitea: $GITEA_URL  Admin user: $GITEA_ADMIN_USER (password: GITEA_ADMIN_PASSWORD in the secrets file)"

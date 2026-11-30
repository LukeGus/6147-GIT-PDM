#!/usr/bin/env bash
# The test accounts (GITEA_TEST_USER_A, GITEA_TEST_USER_B, PORTAL_E2E_USER) are blocked except while a test runs.
#   bash scripts/test-accounts.sh on            let them sign in
#   bash scripts/test-accounts.sh off           delete their tokens and sign ins, then block them
#   bash scripts/test-accounts.sh status        show each one
#   bash scripts/test-accounts.sh run CMD ...   on, run CMD, then off (also on failure or Ctrl+C)
# Test scripts call pdm_with_test_accounts (scripts/gitea-api.sh), so you do not need to run this yourself.
# Blocking alone is not enough: Gitea still takes an old token for git over HTTP, so off deletes the tokens first.
set -euo pipefail
source "$(dirname "$0")/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_TEST_USER_A GITEA_TEST_USER_B PORTAL_E2E_USER GITEA_DB_NAME POSTGRES_PORT

USERS=("$GITEA_TEST_USER_A" "$GITEA_TEST_USER_B" "$PORTAL_E2E_USER")
declare -A PW_SECRET=(["$GITEA_TEST_USER_A"]=GITEA_TEST_A_PASSWORD ["$GITEA_TEST_USER_B"]=GITEA_TEST_B_PASSWORD
    ["$PORTAL_E2E_USER"]=PORTAL_E2E_PASSWORD)

set_login() {
    gitea_auth_token "$(pdm_secret GITEA_ADMIN_TOKEN)"
    gitea_api_ok PATCH "/admin/users/$1" "$(jq -n --arg n "$1" --argjson p "$2" '{login_name: $n, source_id: 0, prohibit_login: $p}')"
}

accounts_on() {
    local u
    for u in "${USERS[@]}"; do set_login "$u" false; done
    gitea_auth_clear
    pdm_log "Test accounts can sign in"
}

accounts_off() {
    local u id n=0 names
    for u in "${USERS[@]}"; do
        # Tokens can only be listed with the account's own password, so allow it for a moment.
        set_login "$u" false
        gitea_auth_basic "$u" "$(pdm_secret "${PW_SECRET[$u]}")"
        gitea_api_ok GET "/users/$u/tokens?limit=50"
        for id in $(jq -r '.[].id' <<< "$API_BODY" | tr -d '\r'); do
            gitea_api_ok DELETE "/users/$u/tokens/$id"
            n=$((n + 1))
        done
        set_login "$u" true
    done
    gitea_auth_clear
    # Gitea has no API for OAuth sign ins (the add-in and website), so remove them in the database.
    names="$(printf "'%s'," "${USERS[@],,}")"
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo -u postgres psql -q -X -v ON_ERROR_STOP=1 -p $POSTGRES_PORT -d $(pdm_quote "$GITEA_DB_NAME") -c $(pdm_quote \
        "DELETE FROM oauth2_grant WHERE user_id IN (SELECT id FROM \"user\" WHERE lower_name IN (${names%,}))")" >/dev/null
    pdm_log "Test accounts blocked ($n tokens and their OAuth sign ins removed)"
}

accounts_status() {
    local u
    gitea_auth_token "$(pdm_secret GITEA_ADMIN_TOKEN)"
    gitea_api_ok GET "/admin/users?limit=50"
    gitea_auth_clear
    for u in "${USERS[@]}"; do
        printf '%-12s %s\n' "$u" "$(jq -r --arg u "$u" '.[] | select(.login == $u) | if .prohibit_login then "blocked" else "can sign in" end' <<< "$API_BODY")"
    done
}

case "${1:-}" in
    on) accounts_on ;;
    off) accounts_off ;;
    status) accounts_status ;;
    run)
        shift
        (($#)) || pdm_die "Use: test-accounts.sh run CMD ..."
        accounts_on
        trap 'accounts_off' EXIT
        trap 'exit 130' INT TERM
        rc=0
        PDM_TEST_ACCOUNTS_ON=1 "$@" || rc=$?
        exit "$rc"
        ;;
    *) pdm_die "Use: test-accounts.sh on | off | status | run CMD ..." ;;
esac

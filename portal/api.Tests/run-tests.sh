#!/usr/bin/env bash
# Runs the portal tests on this PC. Unit tests always run. Integration tests use the real Gitea in the CT with a
# test repo (PORTAL_TEST_REPO, remade each run), two test teams, and the portal_test database over an SSH tunnel.
# Never touches the vault or the portal database. Run: bash portal/api.Tests/run-tests.sh [--unit]
# Other arguments go to the test runner, for example --filter-method "*Release*".
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
[[ "${1:-}" == --unit ]] || pdm_with_test_accounts "$@"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER GITEA_URL GITEA_ORG VAULT_BRANCH GITEA_TEST_USER_A GITEA_TEST_USER_B GITEA_BOT_USER \
    PORTAL_GITEA_USER PORTAL_TEST_REPO PORTAL_TEST_TEAM PORTAL_TEST_ADMINS PORTAL_TEST_DB_NAME PORTAL_TEST_DB_USER \
    PORTAL_TEST_TUNNEL_PORT POSTGRES_PORT GITEA_ADMIN_USER

pdm_dotnet
dotnet="$PDM_DOTNET"
cd "$here"

if [[ "${1:-}" == --unit ]]; then
    exec "$dotnet" test --project Pdm.Portal.Tests.csproj -- --filter-not-trait "Category=Integration"
fi

A="$GITEA_TEST_USER_A"
B="$GITEA_TEST_USER_B"
REPO="${PDM_PORTAL_SUITE_REPO:-$PORTAL_TEST_REPO}"
[[ "$REPO" =~ ^[a-z0-9-]+-test$ && "$REPO" != "$VAULT_REPO" && "$REPO" != "$G12_TEST_REPO" ]] ||
    pdm_die "Choose a separate test repo for the portal suite."
admin_token="$(pdm_secret GITEA_ADMIN_TOKEN)"
work="$(mktemp -d)"
tunnel=""
cleanup() {
    [[ -n "$tunnel" ]] && kill "$tunnel" 2>/dev/null
    if [[ "$REPO" != "$PORTAL_TEST_REPO" ]]; then
        gitea_auth_token "$admin_token"
        gitea_api DELETE "/repos/$GITEA_ORG/$REPO" || echo "Could not remove the temporary API test repo." >&2
    fi
    gitea_auth_clear
    rm -rf "$work"
}
trap cleanup EXIT

echo "== Test repo $GITEA_ORG/$REPO"
gitea_auth_token "$admin_token"
gitea_api DELETE "/repos/$GITEA_ORG/$REPO"
[[ "$API_CODE" == 204 || "$API_CODE" == 404 ]] || pdm_die "Could not delete the old test repo ($API_CODE)"
gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$REPO" --arg b "$VAULT_BRANCH" \
    '{name: $r, description: "Portal tests, made by portal/api.Tests/run-tests.sh", private: true, auto_init: false, default_branch: $b}')"

# Test teams with only this repo: A is on the team, B is an admin.
ensure_team() {
    local name="$1" id
    gitea_api_ok GET "/orgs/$GITEA_ORG/teams?limit=50"
    id="$(jq -r --arg n "$name" '.[] | select(.name == $n) | .id' <<< "$API_BODY")"
    if [[ -z "$id" ]]; then
        gitea_api_ok POST "/orgs/$GITEA_ORG/teams" "$(jq -n --arg n "$name" '{name: $n, description: "Portal tests only",
            permission: "write", includes_all_repositories: false, can_create_org_repo: false,
            units_map: {"repo.code": "write", "repo.releases": "write"}}')"
        id="$(jq -r .id <<< "$API_BODY")"
    fi
    gitea_api_ok PUT "/teams/$id/repos/$GITEA_ORG/$REPO"
    printf '%s' "$id"
}
team_id="$(ensure_team "$PORTAL_TEST_TEAM")"
admins_id="$(ensure_team "$PORTAL_TEST_ADMINS")"
gitea_api_ok PUT "/teams/$team_id/members/$A"
gitea_api_ok PUT "/teams/$admins_id/members/$B"

# Seed it like the vault.
bash "$PDM_ROOT/vault-seed/render.sh" "$work/seed" >/dev/null
(
    cd "$work/seed"
    git init -q -b "$VAULT_BRANCH"
    git add -A
    gitea_git "$GITEA_ADMIN_USER" "$admin_token" commit -qm "Seed portal test repo"
    gitea_git "$GITEA_ADMIN_USER" "$admin_token" push -q "${GITEA_URL}$GITEA_ORG/$REPO.git" "HEAD:$VAULT_BRANCH" 2>/dev/null
) || pdm_die "Could not seed the test repo"

# Tokens like the add-in's sign in (read:user and write:repository), made with each user's password.
# The website work tests check out and check in with them. Old test tokens go first.
user_token() {
    local who="$1" pw="$2" id
    gitea_auth_basic "$who" "$pw"
    gitea_api_ok GET "/users/$who/tokens?limit=50"
    for id in $(jq -r '.[] | select(.name | startswith("pdm-portal-test")) | .id' <<< "$API_BODY"); do
        gitea_api_ok DELETE "/users/$who/tokens/$id"
    done
    gitea_api_ok POST "/users/$who/tokens" "$(jq -n --arg n "pdm-portal-test-$(date +%s)" '{name: $n, scopes: ["read:user", "write:repository"]}')"
    jq -r .sha1 <<< "$API_BODY"
}
export PDM_TEST_PASS_A PDM_TEST_PASS_B PDM_TEST_TOKEN_A PDM_TEST_TOKEN_B
PDM_TEST_PASS_A="$(pdm_secret GITEA_TEST_A_PASSWORD)"
PDM_TEST_PASS_B="$(pdm_secret GITEA_TEST_B_PASSWORD)"
PDM_TEST_TOKEN_A="$(user_token "$A" "$PDM_TEST_PASS_A")"
PDM_TEST_TOKEN_B="$(user_token "$B" "$PDM_TEST_PASS_B")"

echo "== SSH tunnel to PostgreSQL (localhost:$PORTAL_TEST_TUNNEL_PORT)"
pdm_require SSH_PORT
ssh -o BatchMode=yes -o ExitOnForwardFailure=yes -o StrictHostKeyChecking=yes \
    -o "$(pdm_ssh_known_hosts_option)" -p "$SSH_PORT" -N \
    -L "127.0.0.1:$PORTAL_TEST_TUNNEL_PORT:127.0.0.1:$POSTGRES_PORT" "$CT_ADMIN_USER@$CT_IP" &
tunnel=$!
for _ in $(seq 1 30); do
    (echo > "/dev/tcp/127.0.0.1/$PORTAL_TEST_TUNNEL_PORT") 2>/dev/null && break
    sleep 0.5
done
(echo > "/dev/tcp/127.0.0.1/$PORTAL_TEST_TUNNEL_PORT") 2>/dev/null || pdm_die "The SSH tunnel did not open"

export PDM_TEST_DB="Host=127.0.0.1;Port=$PORTAL_TEST_TUNNEL_PORT;Database=$PORTAL_TEST_DB_NAME;Username=$PORTAL_TEST_DB_USER;Password=$(pdm_secret PORTAL_TEST_DB_PASSWORD)"
export PDM_TEST_GITEA_URL="$GITEA_URL" PDM_TEST_ORG="$GITEA_ORG" PDM_TEST_REPO="$REPO" PDM_TEST_BRANCH="$VAULT_BRANCH"
export PDM_TEST_TEAM="$PORTAL_TEST_TEAM" PDM_TEST_ADMINS="$PORTAL_TEST_ADMINS"
export PDM_TEST_SERVICE_USER="$PORTAL_GITEA_USER" PDM_TEST_SERVICE_TOKEN="$(pdm_secret PORTAL_GITEA_TOKEN)"
export PDM_TEST_USER_A="$A" PDM_TEST_USER_B="$B" PDM_TEST_TOKEN_OUTSIDER="$admin_token"

echo "== dotnet test"
"$dotnet" test --project Pdm.Portal.Tests.csproj -- "$@"

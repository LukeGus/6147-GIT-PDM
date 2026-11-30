#!/usr/bin/env bash
# Runs the add-in tests on this PC. Unit tests always run. Integration tests use the real Gitea in the CT with a test repo
# (ADDIN_TEST_REPO, made again each run, with the server hook), and the test users A and B. Never touches the vault.
# Run: bash addin/Pdm.Tests/run-tests.sh [--unit] [more args for the test runner, for example --filter-method "*Offline*"]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
[[ "${1:-}" == --unit ]] || pdm_with_test_accounts "$@"
pdm_load_config
pdm_require GITEA_URL PORTAL_URL GITEA_ORG VAULT_BRANCH GITEA_TEST_USER_A GITEA_TEST_USER_B GITEA_ADMIN_USER \
    ADDIN_TEST_REPO GITEA_BOT_USER PORTAL_TEST_TEAM PORTAL_TEST_ADMINS USER_EMAIL_DOMAIN TEAM_NUMBER ARCHIVE_DIR LFS_MAX_FILE_MB

addin="$PDM_ROOT/addin"
echo "== Build (pdm.exe and tests, staged in addin/out/test)"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$addin/Build-Addin.ps1")" -NoAddin -Configuration Debug -OutDir 'out\test' >/dev/null
out="$addin/out/test"
[[ -f "$out/pdm.exe" ]] || pdm_die "Build did not make pdm.exe"

pdm_dotnet
dotnet="$PDM_DOTNET"
tests="$addin/Pdm.Tests/Pdm.Tests.csproj"
cd "$addin"
if [[ "${1:-}" == --unit ]]; then
    shift
    exec "$dotnet" test --project "$tests" --no-build -- --filter-not-trait "Category=Integration" "$@"
fi

A="$GITEA_TEST_USER_A"
B="$GITEA_TEST_USER_B"
REPO="$ADDIN_TEST_REPO"
admin_token="$(pdm_secret GITEA_ADMIN_TOKEN)"
work="$(mktemp -d)"
# PDM_TEST_KEEP=1 keeps the work folder (logs, clones) to look at after a failure.
cleanup() { gitea_auth_clear; [[ -n "${PDM_TEST_KEEP:-}" ]] && echo "Kept $work" || rm -rf "$work"; }
trap cleanup EXIT

echo "== Test repo $GITEA_ORG/$REPO"
gitea_auth_token "$admin_token"
gitea_api DELETE "/repos/$GITEA_ORG/$REPO"
[[ "$API_CODE" == 204 || "$API_CODE" == 404 ]] || pdm_die "Could not delete the old test repo ($API_CODE)"
gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$REPO" --arg b "$VAULT_BRANCH" \
    '{name: $r, description: "Add-in tests, made by addin/Pdm.Tests/run-tests.sh", private: true, auto_init: false, default_branch: $b}')"

# A is on the test team, B on the test admins. Both teams exist from the portal tests; made here if not.
ensure_team() {
    local name="$1" id
    gitea_api_ok GET "/orgs/$GITEA_ORG/teams?limit=50"
    id="$(jq -r --arg n "$name" '.[] | select(.name == $n) | .id' <<< "$API_BODY")"
    if [[ -z "$id" ]]; then
        gitea_api_ok POST "/orgs/$GITEA_ORG/teams" "$(jq -n --arg n "$name" '{name: $n, description: "Tests only",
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

echo "== Seed it like the vault"
bash "$PDM_ROOT/vault-seed/render.sh" "$work/seed" >/dev/null
(
    cd "$work/seed"
    git init -q -b "$VAULT_BRANCH"
    git add -A
    gitea_git "$GITEA_ADMIN_USER" "$admin_token" commit -qm "Seed add-in test repo"
    gitea_git "$GITEA_ADMIN_USER" "$admin_token" push -q "${GITEA_URL}$GITEA_ORG/$REPO.git" "HEAD:$VAULT_BRANCH" 2>/dev/null
) || pdm_die "Could not seed the test repo"

echo "== Server hook (the bot reads locks for it)"
gitea_auth_token "$admin_token"
gitea_api_ok PUT "/repos/$GITEA_ORG/$REPO/collaborators/$GITEA_BOT_USER" '{"permission": "read"}'
bash "$PDM_ROOT/server/hooks/install-hook.sh" "$REPO" >/dev/null

# Tokens like the add-in's sign in gives: read:user and write:repository. Old test tokens go first.
user_token() {
    local who="$1" pw="$2" id
    gitea_auth_basic "$who" "$pw"
    gitea_api_ok GET "/users/$who/tokens?limit=50"
    for id in $(jq -r '.[] | select(.name | startswith("pdm-addin-test")) | .id' <<< "$API_BODY"); do
        gitea_api_ok DELETE "/users/$who/tokens/$id"
    done
    gitea_api_ok POST "/users/$who/tokens" "$(jq -n --arg n "pdm-addin-test-$(date +%s)" '{name: $n, scopes: ["read:user", "write:repository"]}')"
    jq -r .sha1 <<< "$API_BODY"
}
export PDM_TEST_TOKEN_A PDM_TEST_TOKEN_B
PDM_TEST_TOKEN_A="$(user_token "$A" "$(pdm_secret GITEA_TEST_A_PASSWORD)")"
PDM_TEST_TOKEN_B="$(user_token "$B" "$(pdm_secret GITEA_TEST_B_PASSWORD)")"

# Add-in settings that point at the test repo instead of the vault.
mkdir -p "$work/data"
jq -n --arg g "$GITEA_URL" --arg p "$PORTAL_URL" --arg o "$GITEA_ORG" --arg r "$REPO" --arg b "$VAULT_BRANCH" \
    --arg log "$(cygpath -w "$work/logs")" --arg d "$USER_EMAIL_DOMAIN" --argjson t "$TEAM_NUMBER" --arg a "$ARCHIVE_DIR" \
    --argjson m "$LFS_MAX_FILE_MB" \
    '{giteaUrl: $g, portalUrl: $p, org: $o, repo: $r, branch: $b, vaultPath: "C:\\no-vault-in-tests", vaultFallback: "%TEMP%\\pdm-no-vault",
      lfsConcurrentTransfers: 8, lfsPruneDays: 7, logDir: $log, logKeepDays: 2, userEmailDomain: $d, teamNumber: $t, archiveDir: $a, maxFileMb: $m}' \
    > "$work/pdm.settings.json"

export PDM_SETTINGS PDM_EXE PDM_TOOLS_DIR PDM_DATA_DIR PDM_TEST_WORK PDM_TEST_USER_A="$A" PDM_TEST_USER_B="$B"
PDM_SETTINGS="$(cygpath -w "$work/pdm.settings.json")"
PDM_EXE="$(cygpath -w "$out/pdm.exe")"
PDM_TOOLS_DIR="$(cygpath -w "$out/tools")"
PDM_DATA_DIR="$(cygpath -w "$work/data")"
PDM_TEST_WORK="$(cygpath -w "$work")"

echo "== dotnet test"
"$dotnet" test --project "$tests" --no-build -- "$@"

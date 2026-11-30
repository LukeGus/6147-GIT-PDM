#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_with_test_accounts "$@"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG GITEA_TEST_USER_A GITEA_BOT_USER PORTAL_URL PORTAL_TEST_REPO VAULT_REPO VAULT_BRANCH ADDIN_MIN_VERSION
[[ "$PORTAL_TEST_REPO" != "$VAULT_REPO" && "$ADDIN_MIN_VERSION" != 0.0.0 ]] || pdm_die "Use a test repo with version enforcement on."
curl -fsS "${PORTAL_URL}api/addin" | jq -e --arg v "$ADDIN_MIN_VERSION" '.minimumVersion == $v' >/dev/null ||
    pdm_die "The portal has a different minimum version."
gitea_auth_token "$(pdm_secret GITEA_ADMIN_TOKEN)"
gitea_api_ok PUT "/repos/$GITEA_ORG/$PORTAL_TEST_REPO/collaborators/$GITEA_BOT_USER" '{"permission":"read"}'
gitea_auth_clear
bash "$here/install-hook.sh" "$PORTAL_TEST_REPO"

user="$GITEA_TEST_USER_A"
password="$(pdm_secret GITEA_TEST_A_PASSWORD)"
remote="${GITEA_URL}$GITEA_ORG/$PORTAL_TEST_REPO.git"
work="$(mktemp -d)"
branch="g9-version-$(date +%s)-$$"
pushed=0
cleanup() {
    if ((pushed)); then gitea_git "$user" "$password" -C "$work" push -q "$remote" --delete "$branch" >/dev/null 2>&1 || return; fi
    rm -rf "$work"
}
trap cleanup EXIT

export GIT_LFS_SKIP_SMUDGE=1
gitea_git "$user" "$password" clone --quiet --branch "$VAULT_BRANCH" "$remote" "$work"
marker="$branch.txt"
printf '%s\n' "Add-in version check" > "$work/$marker"
git -C "$work" add "$marker"
git -C "$work" -c user.name="6147 Test" -c user.email="test@pdm.invalid" commit -qm "Test the minimum add-in version"

push() {
    gitea_git "$user" "$password" -C "$work" push "$@" "$remote" "HEAD:refs/heads/$branch"
}

refused() {
    local output
    if output="$(push "$@" 2>&1)"; then
        pushed=1
        pdm_die "The server accepted an unsupported version."
    fi
    [[ "$output" == *"Update 6147 PDM to version $ADDIN_MIN_VERSION"* ]] || pdm_die "The server did not report the minimum version."
}

refused
refused -o pdm-client=0.0.0
refused -o pdm-client=bad
refused -o pdm-maintenance
push -o "pdm-client=$ADDIN_MIN_VERSION"
pushed=1
echo "PASS: missing, old, malformed and unauthorized maintenance versions refused. Supported version accepted."

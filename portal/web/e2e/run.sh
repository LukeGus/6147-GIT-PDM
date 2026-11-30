#!/usr/bin/env bash
# Runs the Playwright tests against the deployed portal (PORTAL_URL). Seeds the test repo first, so the real vault is
# never touched. Passwords go to the tests through the environment only. Run from your PC:
#   bash portal/web/e2e/run.sh            all tests and the screenshots in docs/screenshots/g6
#   bash portal/web/e2e/run.sh --no-seed  skip the seed (faster when the data is already there)
# Other arguments go to Playwright, for example --project=desktop or -g "shop".
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_with_test_accounts "$@"
pdm_load_config
pdm_require PORTAL_URL GITEA_URL PORTAL_TEST_REPO PORTAL_E2E_USER GITEA_ADMIN_USER SEASON TEAM_NUMBER

seed=1
if [[ "${1:-}" == --no-seed ]]; then seed=0; shift; fi
if [[ -n "${PDM_E2E_G12_NUMBER:-}" ]]; then
    pdm_require G12_TEST_REPO
    [[ "$G12_TEST_REPO" != "$VAULT_REPO" ]] || pdm_die "Use the G12 test repo."
    seed=0
fi
((seed)) && bash "$here/seed.sh"

cd "$here/.."
[[ -d node_modules ]] || npm ci --no-audit --no-fund --loglevel=error
npx playwright install chromium >/dev/null
mkdir -p "$PDM_ROOT/docs/screenshots/g6" e2e/.auth

export PORTAL_URL GITEA_URL PDM_E2E_REPO="$PORTAL_TEST_REPO" PDM_E2E_SEASON="$SEASON" PDM_E2E_TEAM="$TEAM_NUMBER"
if [[ -n "${PDM_E2E_G12_NUMBER:-}" ]]; then export PDM_E2E_REPO="$G12_TEST_REPO"; fi
export PDM_E2E_STUDENT="$PORTAL_E2E_USER" PDM_E2E_ADMIN="$GITEA_ADMIN_USER"
PDM_E2E_STUDENT_PASSWORD="$(pdm_secret PORTAL_E2E_PASSWORD)"
PDM_E2E_ADMIN_PASSWORD="$(pdm_secret GITEA_ADMIN_PASSWORD)"
PDM_E2E_ADMIN_TOKEN="$(pdm_secret GITEA_ADMIN_TOKEN)"
export PDM_E2E_STUDENT_PASSWORD PDM_E2E_ADMIN_PASSWORD PDM_E2E_ADMIN_TOKEN
npx playwright test "$@"

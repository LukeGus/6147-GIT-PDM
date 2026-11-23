#!/usr/bin/env bash
# Signs pdm.exe in as the second test person (ADDIN_SECOND_USER, password secret PORTAL_E2E_PASSWORD) under the profile "second".
# Makes a fresh Gitea token for it (old ones from this script go first) and hands it to pdm.exe on stdin, so it is never shown.
# Then use it like a second PC:  addin/out/pdm.exe --profile second --vault "C:\6147 Vault Second" setup
# Usage: bash addin/login-second-user.sh [path to pdm.exe, default addin/out/pdm.exe]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require ADDIN_SECOND_USER
pdm="${1:-$here/out/pdm.exe}"
[[ -f "$pdm" ]] || pdm_die "No pdm.exe at $pdm. Build first: powershell -File addin/Build-Addin.ps1"
who="$ADDIN_SECOND_USER"
trap gitea_auth_clear EXIT

gitea_auth_basic "$who" "$(pdm_secret PORTAL_E2E_PASSWORD)"
gitea_api_ok GET "/users/$who/tokens?limit=50"
for id in $(jq -r '.[] | select(.name | startswith("pdm-second-user")) | .id' <<< "$API_BODY"); do
    gitea_api_ok DELETE "/users/$who/tokens/$id"
done
gitea_api_ok POST "/users/$who/tokens" "$(jq -n --arg n "pdm-second-user-$(date +%s)" '{name: $n, scopes: ["read:user", "write:repository"]}')"
jq -r .sha1 <<< "$API_BODY" | "$pdm" --profile second login --token-stdin

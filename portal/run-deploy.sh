#!/usr/bin/env bash
# Builds the portal API on this PC and installs it in the container. Run from your PC:
#   bash portal/run-deploy.sh
# Needs the .NET SDK from scripts/Install-DotnetSdk.ps1 and portal/api/gitea-setup.sh run once. Safe to run again.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config

PORTAL_EXTRA_REPOS="$PORTAL_TEST_REPO"
pdm_require VAULT_PATH
# Forward slashes, so the backslashes survive the env file. The portal turns them back.
backslash='\'
PORTAL_VAULT_PATH="${VAULT_PATH//"$backslash"//}"
if [[ ${1:-} == --with-g12 ]]; then
    pdm_require G12_TEST_REPO
    PORTAL_EXTRA_REPOS+=",$G12_TEST_REPO"
elif (($#)); then
    pdm_die "Usage: run-deploy.sh [--with-g12]"
fi

KEYS=(PORTAL_USER PORTAL_DIR PORTAL_DATA_DIR PORTAL_CONFIG_DIR PORTAL_INTERNAL_PORT POSTGRES_PORT PORTAL_DB_NAME
    PORTAL_DB_USER PORTAL_URL GITEA_URL GITEA_INTERNAL_PORT GITEA_ORG VAULT_REPO VAULT_BRANCH PORTAL_EXTRA_REPOS
    GITEA_TEAM_ALL GITEA_TEAM_ADMINS PORTAL_GITEA_USER ADDIN_OAUTH_REDIRECT PORTAL_LOCK_POLL_SECONDS ARCHIVE_DIR
    PORTAL_MAX_PREVIEW_MB PORTAL_MAX_SHOP_FILE_MB PORTAL_MAX_CHECKIN_MB PORTAL_WEB_CLIENT PORTAL_VAULT_PATH ADDIN_TEMPLATES_DIR PORTAL_SYSTEM_USER_PREFIX USER_EMAIL_DOMAIN
    ADDIN_MIN_VERSION ADDIN_UPDATE_URL GITEA_ADMIN_USER)
pdm_require CT_HOSTNAME CT_IP CT_ADMIN_USER DOTNET_SDK_VERSION PORTAL_OAUTH_APP_NAME ADDIN_OAUTH_APP_NAME "${KEYS[@]}"
trap 'gitea_auth_clear; rm -rf "${work:-}"' EXIT

for s in PORTAL_DB_PASSWORD PORTAL_GITEA_TOKEN PORTAL_OAUTH_CLIENT_SECRET WEBHOOK_SECRET HOOK_SHARED_SECRET; do
    printf -v "$s" '%s' "$(pdm_secret "$s")"
done

# Client ids are not secret. Read them from Gitea so nothing has to be copied by hand.
gitea_auth_token "$PORTAL_GITEA_TOKEN"
gitea_api_ok GET "/user/applications/oauth2?limit=50"
PORTAL_OAUTH_CLIENT_ID="$(jq -r --arg name "$PORTAL_OAUTH_APP_NAME" '.[] | select(.name == $name) | .client_id' <<< "$API_BODY")"
ADDIN_OAUTH_CLIENT_ID="$(jq -r --arg name "$ADDIN_OAUTH_APP_NAME" '.[] | select(.name == $name) | .client_id' <<< "$API_BODY")"
[[ -n "$PORTAL_OAUTH_CLIENT_ID" && -n "$ADDIN_OAUTH_CLIENT_ID" ]] || pdm_die "OAuth apps missing. Run: bash portal/api/gitea-setup.sh"

pdm_dotnet
dotnet="$PDM_DOTNET"

sha="$(git -C "$PDM_ROOT" rev-parse --short=10 HEAD)"
git -C "$PDM_ROOT" diff --quiet HEAD -- portal/api || sha="$sha-dirty"
RELEASE="$(date +%Y%m%d-%H%M%S)-$sha"

work="$(mktemp -d)"
chmod 700 "$work"
pdm_log "Building the portal ($RELEASE)"
(cd "$here" && "$dotnet" publish api/Pdm.Portal.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishSingleFile=false -p:DebugType=none -o "$work/app" -nologo -v q >&2)
mkdir -p "$work/run"
tar -C "$work/app" --owner=0 --group=0 -czf "$work/run/app.tar.gz" .
cp "$here/api/deploy/deploy.sh" "$here/api/deploy/portal.env.template" "$here/api/deploy/portal.service.template" "$work/run/"
pdm_write_env "$work/run/env.sh" RELEASE "${KEYS[@]}" PORTAL_DB_PASSWORD PORTAL_GITEA_TOKEN PORTAL_OAUTH_CLIENT_ID \
    PORTAL_OAUTH_CLIENT_SECRET ADDIN_OAUTH_CLIENT_ID WEBHOOK_SECRET HOOK_SHARED_SECRET

pdm_log "Installing on $CT_HOSTNAME ($CT_IP), $(du -h "$work/run/app.tar.gz" | cut -f1) to send"
pdm_ct_run_dir "$work/run" deploy.sh
pdm_log "Done. API: ${PORTAL_URL}api/health"

#!/usr/bin/env bash
set -euo pipefail
set +x
umask 077
source "$(dirname "$0")/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG GITEA_TEAM_ALL GITEA_TEAM_ADMINS PORTAL_SYSTEM_USER_PREFIX USER_EMAIL_DOMAIN

[[ $# == 3 ]] || pdm_die 'Usage: bash scripts/add-member.sh <user-name> "<display name>" Team|Admins'
login="$1" name="$2" role="$3"
[[ "$login" =~ ^[a-z0-9][a-z0-9-]{1,38}$ ]] || pdm_die "Use 2 to 39 lower case letters, digits or dashes."
[[ "$login" != "$PORTAL_SYSTEM_USER_PREFIX"* ]] || pdm_die "That user name is reserved for the system."
[[ "$name" =~ [^[:space:]] && "$name" != *[[:cntrl:]]* && ${#name} -le 80 ]] || pdm_die "Enter a display name of up to 80 characters."
[[ "$role" == Team || "$role" == Admins ]] || pdm_die "Choose Team or Admins."

secrets="$(pdm_secrets_file)"
secret_dir="$(cd "$(dirname "$secrets")" && pwd -P)"
repo_dir="$(cd "$PDM_ROOT" && pwd -P)"
case "${secret_dir,,}/" in "${repo_dir,,}/"*) pdm_die "Store the secrets file outside the repo." ;; esac
[[ ! -L "$secrets" ]] || pdm_die "Use a regular secrets file."
lock="$secrets.add-member"
mkdir "$lock" 2>/dev/null || pdm_die "Another add may be running. See the runbook."
trap 'gitea_auth_clear; rmdir "$lock"' EXIT

member_api() {
    gitea_api "$1" "$2" "${3:-}"
    [[ " $4 " == *" $API_CODE "* ]] || pdm_die "Gitea returned $API_CODE for $1 $2."
}

gitea_auth_token "$(pdm_secret GITEA_ADMIN_TOKEN)"
member_api GET "/orgs/$GITEA_ORG/teams?limit=50" "" 200
team="$(jq -er --arg n "$GITEA_TEAM_ALL" '.[] | select(.name == $n) | .id' <<< "$API_BODY")"
if [[ "$role" == Admins ]]; then
    admins="$(jq -er --arg n "$GITEA_TEAM_ADMINS" '.[] | select(.name == $n) | .id' <<< "$API_BODY")"
fi

key="MEMBER_TEMP_${login^^}"
key="${key//-/_}"
member_api GET "/users/$login" "" "200 404"
if [[ "$API_CODE" == 404 ]]; then
    words=(ash bark barn bay bear bean beech beef bench berry brass bread
        bush card cart cat crab desk duck farm fern gear gem grass hawk mash
        neck pear ram red track wrench)
    digits=23456789
    # Three words, so it is never shorter than GITEA_MIN_PASSWORD_LENGTH (12).
    random="$(openssl rand -hex 5)"
    first=$((16#${random:0:2} % ${#words[@]}))
    second=$((16#${random:2:2} % ${#words[@]}))
    third=$((16#${random:4:2} % ${#words[@]}))
    tens=$((16#${random:6:2} % ${#digits}))
    ones=$((16#${random:8:2} % ${#digits}))
    pw="${words[first]}-${words[second]}-${words[third]}-${digits:tens:1}${digits:ones:1}"
    pdm_set_secret "$key" "$pw"
    body="$(printf '%s' "$pw" | jq -Rs --arg u "$login" --arg n "$name" --arg email "$login@$USER_EMAIL_DOMAIN" \
        '{username:$u, login_name:$u, full_name:$n, email:$email, password:., source_id:0,
          must_change_password:true, send_notify:false, visibility:"private"}')"
    member_api POST /admin/users "$body" 201
    unset pw body
    pdm_log "Created $login. Temporary password saved as $key in the secrets file."
else
    pdm_secret_defined "$key" || pdm_die "That user name already exists. Manage the account in the portal."
    jq -e --arg n "$name" '.full_name == $n' <<< "$API_BODY" >/dev/null ||
        pdm_die "The existing account has a different display name."
fi
member_api PUT "/teams/$team/members/$login" "" 204
if [[ "$role" == Admins ]]; then
    member_api PUT "/teams/$admins/members/$login" "" 204
fi
pdm_log "Team access set for $login ($role)."

#!/usr/bin/env bash
# Gitea API helpers for scripts run from the PC. Use after lib.sh: source "$PDM_ROOT/scripts/gitea-api.sh"
# Tokens and passwords go in a header file or stdin, never on a command line.

# Runs a gitea CLI command as the Gitea user in the container. Prints its output.
gitea_cli() {
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct \
        "cd / && sudo -u $(pdm_quote "$GITEA_USER") GITEA_WORK_DIR=$(pdm_quote "$GITEA_DATA_DIR") /usr/local/bin/gitea --work-path $(pdm_quote "$GITEA_DATA_DIR") --config $(pdm_quote "$GITEA_CONFIG_DIR/app.ini") $(pdm_quote "$@")"
}

# True if a Gitea user exists (checked with the CLI, so it works before any token exists).
gitea_user_exists() {
    gitea_cli admin user list | awk 'NR > 1 {print tolower($2)}' | grep -qx "$(tr '[:upper:]' '[:lower:]' <<< "$1")"
}

# Sets the auth used by gitea_api. gitea_auth_token TOKEN or gitea_auth_basic USER PASSWORD.
GITEA_API_HDR=""
_gitea_hdr_file() {
    [[ -n "$GITEA_API_HDR" ]] || { GITEA_API_HDR="$(mktemp)"; chmod 600 "$GITEA_API_HDR"; }
}
gitea_auth_token() { _gitea_hdr_file; printf 'Authorization: token %s\n' "$1" > "$GITEA_API_HDR"; }
gitea_auth_basic() {
    _gitea_hdr_file
    printf 'Authorization: Basic %s\n' "$(printf '%s:%s' "$1" "$2" | base64 | tr -d '\r\n')" > "$GITEA_API_HDR"
}
gitea_auth_clear() { [[ -z "$GITEA_API_HDR" ]] || rm -f "$GITEA_API_HDR"; GITEA_API_HDR=""; }

# gitea_api METHOD PATH [JSON body]. Sets API_CODE and API_BODY. PATH starts after /api/v1.
gitea_api() {
    local method="$1" path="$2" body="${3:-}" out
    local args=(-sS -X "$method" -H "Accept: application/json" -w $'\n%{http_code}')
    [[ -z "$GITEA_API_HDR" ]] || args+=(-H "@$GITEA_API_HDR")
    if [[ -n "$body" ]]; then
        out="$(printf '%s' "$body" | curl "${args[@]}" -H "Content-Type: application/json" --data-binary @- "${GITEA_URL}api/v1$path")"
    else
        out="$(curl "${args[@]}" "${GITEA_URL}api/v1$path")"
    fi
    API_CODE="${out##*$'\n'}"
    API_BODY="${out%$'\n'*}"
}

# Like gitea_api but stops the script unless the status is one of the allowed codes (default 2xx).
gitea_api_ok() {
    local allowed="${4:-200 201 204}"
    gitea_api "$1" "$2" "${3:-}"
    [[ " $allowed " == *" $API_CODE "* ]] || pdm_die "Gitea API $1 $2 returned $API_CODE: $(head -c 300 <<< "$API_BODY")"
}

# Runs git as USER with PASSWORD (or a token). The password goes through an env var and a one shot credential
# helper, so nothing is saved and Windows Credential Manager is never asked. Usage: gitea_git USER PASSWORD git-args...
gitea_git() {
    local who="$1" pw="$2"
    shift 2
    # shellcheck disable=SC2016
    local helper='!f() { test "$1" = get || exit 0; echo "username=$PDM_GIT_USER"; echo "password=$PDM_GIT_PASS"; }; f'
    PDM_GIT_USER="$who" PDM_GIT_PASS="$pw" GIT_TERMINAL_PROMPT=0 git -c credential.helper= -c core.autocrlf=false \
        -c "credential.helper=$helper" -c "user.name=$who" -c "user.email=$who@pdm.invalid" "$@"
}

# Test scripts call this right after loading the helpers: pdm_with_test_accounts "$@"
# Reruns the script with the test accounts allowed to sign in, and blocks them again when it ends.
pdm_with_test_accounts() {
    [[ -z "${PDM_TEST_ACCOUNTS_ON:-}" ]] || return 0
    exec bash "$PDM_ROOT/scripts/test-accounts.sh" run bash "$0" "$@"
}

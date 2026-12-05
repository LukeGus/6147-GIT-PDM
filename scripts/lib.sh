#!/usr/bin/env bash
# Shared helpers for 6147 PDM bash scripts. Use with: source "$(dirname "$0")/lib.sh"
# Config: config/vultr.env, or the file in $PDM_CONFIG.
# Secrets: read by name from the secrets file, never printed or logged.

PDM_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PDM_EXAMPLE_CONFIG="$PDM_ROOT/config/example.env"
PDM_INT_KEYS=(TEAM_NUMBER SEASON SSH_PORT CADDY_ADMIN_PORT
    GITEA_INTERNAL_PORT PORTAL_INTERNAL_PORT SW_MAJOR SW_YEAR POSTGRES_PORT POSTGRES_MAJOR LFS_TEST_SIZE_MB ADDIN_LOG_KEEP_DAYS LFS_CONCURRENT_TRANSFERS LFS_MAX_RETRIES LFS_PRUNE_DAYS
    PG_SHARED_BUFFERS_MB PG_EFFECTIVE_CACHE_MB PG_WORK_MEM_MB PG_MAINT_WORK_MEM_MB PG_MAX_CONNECTIONS PORTAL_LOCK_POLL_SECONDS PORTAL_MAX_PREVIEW_MB
    PORTAL_MAX_SHOP_FILE_MB PORTAL_MAX_CHECKIN_MB PORTAL_TEST_TUNNEL_PORT
    BACKUP_KEEP_DAYS BACKUP_KEEP_MONTHS BACKUP_LOCK_DAYS BACKUP_CHECK_PERCENT BACKUP_MAX_AGE_HOURS GITEA_MIN_PASSWORD_LENGTH LFS_MAX_FILE_MB)
PDM_IP_KEYS=(CT_IP PUBLIC_IP)
PDM_URL_KEYS=(GITEA_URL PORTAL_URL ADDIN_UPDATE_URL)

pdm_log() { printf '[%s] %s\n' "$(date +%H:%M:%S)" "$*" >&2; }
pdm_die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

# Prints "KEY<TAB>value" for each setting in an env file. Plain KEY=value only, no shell code.
pdm_read_env() {
    local file="$1" line key val n=0
    [[ -f "$file" ]] || { printf 'ERROR: file not found: %s\n' "$file" >&2; return 1; }
    while IFS= read -r line || [[ -n "$line" ]]; do
        n=$((n + 1))
        line="${line%$'\r'}"
        [[ "$line" =~ ^[[:space:]]*(#|$) ]] && continue
        if [[ ! "$line" =~ ^([A-Z][A-Z0-9_]*)=(.*)$ ]]; then
            printf 'ERROR: %s line %d is not KEY=value\n' "$file" "$n" >&2
            return 1
        fi
        key="${BASH_REMATCH[1]}"
        val="${BASH_REMATCH[2]}"
        val="${val#"${val%%[![:space:]]*}"}"
        val="${val%"${val##*[![:space:]]}"}"
        if [[ "$val" =~ ^\"(.*)\"$ || "$val" =~ ^\'(.*)\'$ ]]; then
            val="${BASH_REMATCH[1]}"
        fi
        printf '%s\t%s\n' "$key" "$val"
    done < "$file"
}

pdm_env_keys() { pdm_read_env "$1" | cut -f1; }

# Loads the config into exported variables. Sets PDM_CONFIG_FILE and PDM_CONFIG_KEYS.
pdm_load_config() {
    local file="${1:-${PDM_CONFIG:-$PDM_ROOT/config/vultr.env}}" data key val
    data="$(pdm_read_env "$file")" || pdm_die "Could not read config $file"
    PDM_CONFIG_FILE="$file"
    PDM_CONFIG_KEYS=()
    while IFS=$'\t' read -r key val; do
        [[ -n "$key" ]] || continue
        printf -v "$key" '%s' "$val"
        export "${key?}"
        PDM_CONFIG_KEYS+=("$key")
    done <<< "$data"
}

# Stops with a plain message if any key is missing or empty.
pdm_require() {
    local key missing=()
    for key in "$@"; do
        [[ -n "${!key:-}" ]] || missing+=("$key")
    done
    ((${#missing[@]} == 0)) || pdm_die "Missing in ${PDM_CONFIG_FILE:-config}: ${missing[*]}"
}

pdm_is_ipv4() {
    local ip="$1" part
    [[ "$ip" =~ ^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})$ ]] || return 1
    for part in "${BASH_REMATCH[@]:1}"; do ((part <= 255)) || return 1; done
}

# Checks the loaded config. Prints OK or FAIL per check, returns the number of FAILs.
pdm_check_config() {
    local fails=0 key ex_keys extra
    _ok() { printf 'OK    %s\n' "$*"; }
    _fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }

    ex_keys="$(pdm_env_keys "$PDM_EXAMPLE_CONFIG")" || { _fail "read example.env"; return 1; }
    local missing=()
    for key in $ex_keys; do
        [[ -n "${!key:-}" ]] || missing+=("$key")
    done
    if ((${#missing[@]} == 0)); then _ok "all keys from example.env are set"; else _fail "missing or empty: ${missing[*]}"; fi

    extra=()
    for key in "${PDM_CONFIG_KEYS[@]}"; do
        grep -qx "$key" <<< "$ex_keys" || extra+=("$key")
    done
    if ((${#extra[@]} == 0)); then _ok "no keys missing from example.env"; else _fail "add to example.env: ${extra[*]}"; fi

    local before=$fails
    for key in "${PDM_INT_KEYS[@]}"; do
        [[ "${!key:-}" =~ ^[0-9]+$ ]] || _fail "$key must be a whole number"
    done
    ((fails == before)) && _ok "number values are whole numbers"

    before=$fails
    for key in "${PDM_IP_KEYS[@]}"; do
        pdm_is_ipv4 "${!key:-}" || _fail "$key is not an IPv4 address"
    done
    ((fails == before)) && _ok "IP values are valid"

    before=$fails
    for key in "${PDM_URL_KEYS[@]}"; do
        [[ "${!key:-}" =~ ^https://[^/:]+/(.+/)?$ ]] || _fail "$key must be https://<name>/ and end with /"
    done
    ((fails == before)) && _ok "URL values are valid"

    if [[ "${DATA_DISK:-}" == /dev/* && "${DATA_MOUNT:-}" == /* ]]; then _ok "DATA_DISK and DATA_MOUNT are paths"; else _fail "DATA_DISK must be /dev/... and DATA_MOUNT an absolute path"; fi

    if [[ "${SEASON:-}" =~ ^20[0-9]{2}$ ]]; then _ok "SEASON looks like a year"; else _fail "SEASON must be a year like 2027"; fi
    return "$fails"
}

# Turns a config path into one bash can open (handles %USERPROFILE%, ~ and C:\ paths).
pdm_expand_path() {
    local p="$1" home="${USERPROFILE:-$HOME}"
    p="${p//%USERPROFILE%/$home}"
    [[ "$p" == "~"* ]] && p="$HOME${p:1}"
    if command -v cygpath >/dev/null 2>&1; then p="$(cygpath -u "$p")"; else p="${p//\\//}"; fi
    printf '%s\n' "$p"
}

pdm_secret_names() { sed -e 's/\r$//' -e '/^[[:space:]]*\(#\|$\)/d' "$PDM_ROOT/config/secret-names.txt"; }

pdm_secrets_file() { pdm_expand_path "${PDM_SECRETS_FILE:-${SECRETS_FILE:-%USERPROFILE%\\.6147-pdm\\secrets.env}}"; }

# True if the secrets file has a line for NAME (value may be empty). Never prints the value.
pdm_secret_defined() {
    local file
    file="$(pdm_secrets_file)"
    [[ -f "$file" ]] && grep -qE "^$1=" "$file"
}

# Prints the value of secret NAME for capture: pw="$(pdm_secret NAME)". Fails if empty.
pdm_secret() {
    local name="$1" file line val=""
    file="$(pdm_secrets_file)"
    [[ -f "$file" ]] || pdm_die "Secrets file not found: $file"
    while IFS= read -r line || [[ -n "$line" ]]; do
        line="${line%$'\r'}"
        if [[ "$line" == "$name="* ]]; then val="${line#*=}"; break; fi
    done < "$file"
    [[ -n "$val" ]] || pdm_die "Secret $name is empty or missing in $file"
    printf '%s' "$val"
}

# Saves secret NAME (replaces its line or adds one). Never prints the value.
pdm_set_secret() {
    local name="$1" value="$2" file tmp line found=0
    [[ "$name" =~ ^[A-Z][A-Z0-9_]*$ ]] || pdm_die "Bad secret name: $name"
    [[ "$value" != *$'\n'* && "$value" != *$'\r'* ]] || pdm_die "Secret $name cannot contain a line break"
    file="$(pdm_secrets_file)"
    mkdir -p "$(dirname "$file")"
    tmp="$file.tmp.$$"
    : > "$tmp"
    if [[ -f "$file" ]]; then
        while IFS= read -r line || [[ -n "$line" ]]; do
            line="${line%$'\r'}"
            if ((found == 0)) && [[ "$line" == "$name="* ]]; then line="$name=$value"; found=1; fi
            printf '%s\r\n' "$line" >> "$tmp"
        done < "$file"
    fi
    ((found)) || printf '%s=%s\r\n' "$name" "$value" >> "$tmp"
    mv -f "$tmp" "$file"
}

# Random string of letters and digits, default 32 long.
pdm_random() {
    local n="${1:-32}" out=""
    while ((${#out} < n)); do out+="$(openssl rand -base64 48 | tr -dc 'A-Za-z0-9')"; done
    printf '%s' "${out:0:n}"
}

# Makes a random value for secret NAME if it is empty. Kind: password (32 letters and digits), long (64) or jwt.
pdm_ensure_secret() {
    local name="$1" kind="${2:-password}" val
    if (pdm_secret "$name") >/dev/null 2>&1; then return 0; fi
    case "$kind" in
        jwt) val="$(openssl rand 32 | base64 | tr '+/' '-_' | tr -d '=\r\n')" ;;
        long) val="$(pdm_random 64)" ;;
        *) val="$(pdm_random 32)" ;;
    esac
    pdm_set_secret "$name" "$val"
    pdm_log "Made a new value for secret $name. Copy it to your password manager."
}

# Quotes each argument so it survives being sent as one SSH command line.
pdm_quote() { local out="" a; for a in "$@"; do out+="$(printf '%q' "$a") "; done; printf '%s' "${out% }"; }

# SSH into the server. PDM_CT_USER overrides the user (for example root during first setup).
pdm_known_hosts() { printf '%s\n' "${PDM_CT_KNOWN_HOSTS:-$HOME/.ssh/known_hosts}"; }

pdm_ssh_known_hosts_option() {
    local path
    path="$(pdm_known_hosts)"
    if command -v cygpath >/dev/null 2>&1; then path="$(cygpath -m "$path")"; fi
    printf 'UserKnownHostsFile="%s"\n' "$path"
}

pdm_ct_host_key_name() {
    if [[ "$SSH_PORT" == 22 ]]; then printf '%s\n' "$CT_IP"; else printf '[%s]:%s\n' "$CT_IP" "$SSH_PORT"; fi
}

pdm_ssh_ct() {
    pdm_require CT_IP CT_ADMIN_USER SSH_PORT
    ssh -o BatchMode=yes -o ConnectTimeout=10 -o StrictHostKeyChecking=yes \
        -o "$(pdm_ssh_known_hosts_option)" -o "HostKeyAlias=$(pdm_ct_host_key_name)" \
        -p "${PDM_CT_SSH_PORT:-$SSH_PORT}" "${PDM_CT_USER:-$CT_ADMIN_USER}@$CT_IP" "$@"
}

# Copies folder DIR into a fresh root-only temp folder in the container, runs SCRIPT there as root, then deletes it.
# Use it to send files with secrets: nothing secret goes on a command line.
pdm_ct_run_dir() {
    local dir="$1" script="$2"
    shift 2
    tar -C "$dir" --owner=0 --group=0 -cf - . | PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct \
        "sudo bash -c $(pdm_quote 'umask 077; d=$(mktemp -d /root/pdm-run.XXXXXX); trap "rm -rf \"$d\"" EXIT; tar --no-same-owner --no-same-permissions -xf - -C "$d" && cd "$d" && bash "./$0" "$@"' "$script" "$@")"
}

# Writes KEY=value lines (bash quoted) for the named variables, for sending with pdm_ct_run_dir.
pdm_write_env() {
    local file="$1" key
    shift
    : > "$file"
    for key in "$@"; do printf '%s=%q\n' "$key" "${!key}" >> "$file"; done
}

# Finds the .NET SDK: the per user one from scripts/Install-DotnetSdk.ps1 on Windows, else $DOTNET_ROOT, ~/.dotnet
# or a system install on Linux. Sets PDM_DOTNET and DOTNET_ROOT.
pdm_dotnet() {
    local base="${LOCALAPPDATA:-$HOME/AppData/Local}" dir
    command -v cygpath >/dev/null 2>&1 && base="$(cygpath -u "$base")"
    export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
    for dir in "$base/Microsoft/dotnet" ${DOTNET_ROOT:+"$DOTNET_ROOT"} "$HOME/.dotnet" /usr/share/dotnet /usr/lib/dotnet; do
        if [[ -x "$dir/dotnet.exe" || -x "$dir/dotnet" ]]; then
            export DOTNET_ROOT="$dir"
            PDM_DOTNET="$dir/dotnet"
            return
        fi
    done
    pdm_die "No .NET SDK found. Windows: powershell -File scripts\Install-DotnetSdk.ps1. Linux: install it to ~/.dotnet"
}

# Cloudflare's current IP ranges (IPv4 and IPv6), space separated. Public list, no token needed.
pdm_cloudflare_ips() {
    local ips
    ips="$(curl -fsS --retry 3 https://api.cloudflare.com/client/v4/ips | jq -r '.result.ipv4_cidrs[], .result.ipv6_cidrs[]' | tr -d '\r')" ||
        pdm_die "Could not get Cloudflare's IP ranges"
    (($(wc -l <<< "$ips") >= 10)) || pdm_die "Cloudflare's IP list looks wrong"
    printf '%s' "$ips" | tr '\n' ' '
}

# Cloudflare API with CLOUDFLARE_API_TOKEN. pdm_cf METHOD PATH [JSON body]. Sets CF_BODY, stops on an error.
pdm_cf() {
    local method="$1" path="$2" body="${3:-}" hdr args
    hdr="$(mktemp)"
    chmod 600 "$hdr"
    printf 'Authorization: Bearer %s\n' "$(pdm_secret CLOUDFLARE_API_TOKEN)" > "$hdr"
    args=(-sS -X "$method" -H "@$hdr" -H "Content-Type: application/json")
    if [[ -n "$body" ]]; then CF_BODY="$(printf '%s' "$body" | curl "${args[@]}" --data-binary @- "https://api.cloudflare.com/client/v4$path")"
    else CF_BODY="$(curl "${args[@]}" "https://api.cloudflare.com/client/v4$path")"; fi
    rm -f "$hdr"
    jq -e '.success == true' <<< "$CF_BODY" >/dev/null ||
        pdm_die "Cloudflare API $method $path: $(jq -c '.errors' <<< "$CF_BODY" 2>/dev/null | head -c 300)"
}

# Zone id of CLOUDFLARE_ZONE.
pdm_cf_zone_id() {
    pdm_cf GET "/zones?name=$CLOUDFLARE_ZONE"
    jq -r '.result[0].id // empty' <<< "$CF_BODY" | tr -d '\r'
}

# Host name from a URL: https://git.example.org/ gives git.example.org
pdm_host() { local h="${1#*://}"; printf '%s\n' "${h%%/*}"; }

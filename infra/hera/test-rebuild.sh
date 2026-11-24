#!/usr/bin/env bash
set -euo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require REBUILD_CT_ID REBUILD_CT_HOSTNAME REBUILD_CT_IP CT_ID CT_HOSTNAME CT_IP CT_GATEWAY CT_CIDR \
    PVE_NODE PVE_HOST PVE_BRIDGE GITEA_PUBLIC_PORT PORTAL_PUBLIC_PORT ADDIN_UPDATE_PORT
[[ "$REBUILD_CT_ID" != "$CT_ID" && "$REBUILD_CT_HOSTNAME" != "$CT_HOSTNAME" &&
    "$REBUILD_CT_IP" != "$CT_IP" && "$REBUILD_CT_IP" != "$CT_GATEWAY" &&
    " ${PVE_PROTECTED_VMIDS:-} " != *" $REBUILD_CT_ID "* ]] || pdm_die "Choose a spare container and address."
[[ "$REBUILD_CT_ID" =~ ^[1-9][0-9]+$ && "$REBUILD_CT_HOSTNAME" =~ ^[a-z0-9-]+$ ]] ||
    pdm_die "Invalid rebuild container ID or hostname."
pdm_ip_in_subnet "$REBUILD_CT_IP" "$CT_SUBNET" ||
    pdm_die "The rebuild address must be on the private subnet."

umask 077
secrets_dir="$(cd "$(dirname "$(pdm_secrets_file)")" && pwd -P)"

destroy_owned() {
    pdm_ssh_hera "bash -s -- $(pdm_quote "$PVE_NODE" "$CT_ID" "$CT_HOSTNAME" "$CT_IP/$CT_CIDR" \
        "$PVE_BRIDGE" "$PDM_CT_REBUILD_MARKER")" <<'REMOTE'
set -euo pipefail
node=$1 id=$2 name=$3 address=$4 bridge=$5 marker=$6
[[ "$(hostname -s)" == "$node" ]]
present="$(pvesh get /cluster/resources --type vm --output-format json | python3 -c '
import json, sys
matches = [g for g in json.load(sys.stdin) if g["vmid"] == int(sys.argv[1])]
for g in matches:
    print(g["node"], g["type"], g["name"])
' "$id")"
[[ -n "$present" ]] || exit 0
[[ "$present" == "$node lxc $name" ]] || { echo "CT $id identity differs. Leaving it alone." >&2; exit 1; }
owned() {
    local cfg
    cfg="$(pct config "$id")"
    grep -qxF "description: ${marker}%0A" <<< "$cfg" &&
        grep -qxF "hostname: $name" <<< "$cfg" &&
        awk -v ip="ip=$address" -v br="bridge=$bridge" '
            /^net0:/ {
                sub(/^net0: /, "")
                n = split($0, fields, ",")
                for (i = 1; i <= n; i++) { has_ip += fields[i] == ip; has_br += fields[i] == br }
            }
            END { exit !(has_ip && has_br) }' <<< "$cfg"
}
owned || { echo "Could not verify ownership of CT $id. Leaving it alone." >&2; exit 1; }
if [[ "$(pct status "$id")" == "status: running" ]]; then pct stop "$id"; fi
owned
pct destroy "$id"
echo "Removed the disposable CT $id."
REMOTE
}

cleanup() {
    local status=$?
    trap - EXIT
    if destroy_owned; then
        rm -rf -- "$work"
    else
        pdm_log "Cleanup needs attention. Rebuild files are in $work."
        status=1
    fi
    exit "$status"
}

if [[ "${1:-}" == --cleanup && $# == 2 ]]; then
    work="$(cd "$(pdm_expand_path "$2")" && pwd -P)"
    [[ "$(dirname "$work")" == "$secrets_dir" && "$(basename "$work")" =~ ^rebuild\.[A-Za-z0-9]+$ ]] ||
        pdm_die "Use the work directory from the rebuild failure."
    read -r PDM_CT_REBUILD_MARKER < "$work/owner"
    PDM_CT_REBUILD_MARKER="${PDM_CT_REBUILD_MARKER%$'\r'}"
    [[ "$PDM_CT_REBUILD_MARKER" =~ ^6147-pdm-rebuild-[A-Za-z0-9]{24}$ ]] || pdm_die "Invalid rebuild ownership marker."
    CT_ID="$REBUILD_CT_ID" CT_HOSTNAME="$REBUILD_CT_HOSTNAME" CT_IP="$REBUILD_CT_IP"
    cleanup
fi
(($# == 0)) || pdm_die "Usage: test-rebuild.sh [--cleanup WORK_DIRECTORY]"

work="$(mktemp -d "$secrets_dir/rebuild.XXXXXX")"
export PDM_CT_REBUILD_MARKER="6147-pdm-rebuild-$(pdm_random 24)"
printf '%s\n' "$PDM_CT_REBUILD_MARKER" > "$work/owner"
export PDM_CONFIG="$work/rebuild.env" PDM_SECRETS_FILE="$work/secrets.env" PDM_CT_KNOWN_HOSTS="$work/known_hosts"

for key in "${PDM_CONFIG_KEYS[@]}"; do
    case "$key" in
        CT_ID) value="$REBUILD_CT_ID" ;;
        CT_HOSTNAME) value="$REBUILD_CT_HOSTNAME" ;;
        CT_IP) value="$REBUILD_CT_IP" ;;
        CT_ONBOOT) value=0 ;;
        GITEA_URL|PORTAL_URL|ADDIN_UPDATE_URL) value="${!key//"$CT_IP"/"$REBUILD_CT_IP"}" ;;
        *) value="${!key}" ;;
    esac
    printf '%s=%s\n' "$key" "$value"
done > "$PDM_CONFIG"
pdm_load_config
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
while read -r name; do printf '%s=\n' "$name"; done < <(pdm_secret_names) > "$PDM_SECRETS_FILE"
bash "$PDM_ROOT/scripts/check-config.sh"

for pass in 1 2; do
    pdm_log "Clean build $pass of CT $CT_ID"
    bash "$PDM_ROOT/infra/hera/create-ct.sh"
    bash "$PDM_ROOT/infra/container/run-base.sh"
    bash "$PDM_ROOT/server/gitea/run-setup.sh"
    bash "$PDM_ROOT/server/gitea/admin-setup.sh"
    bash "$PDM_ROOT/portal/run-deploy.sh"
    bash "$PDM_ROOT/portal/web/run-deploy.sh"
    bash "$PDM_ROOT/vault-seed/push-seed.sh"
    bash "$PDM_ROOT/vault-seed/release-templates.sh"
    bash "$PDM_ROOT/infra/container/check.sh" --reboot
    bash "$PDM_ROOT/scripts/test-server.sh"
    destroy_owned
done

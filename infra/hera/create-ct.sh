#!/usr/bin/env bash
# Creates and starts the PDM container on the Proxmox host. Run from your PC: bash infra/hera/create-ct.sh
# Safe to run again. Refuses to touch an existing guest with the same id but another name.
set -euo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require PVE_HOST PVE_SSH_USER PVE_STORAGE PVE_TEMPLATE_STORAGE PVE_BRIDGE CT_ID CT_HOSTNAME CT_IP \
    CT_CIDR CT_GATEWAY CT_DNS CT_CORES CT_MEMORY_MB CT_SWAP_MB CT_DISK_GB CT_UNPRIVILEGED CT_NESTING \
    CT_ONBOOT CT_TEMPLATE CT_ADMIN_USER SSH_PUBKEY_PATH TIMEZONE PVE_NODE SSH_PORT

if [[ " ${PVE_PROTECTED_VMIDS:-} " == *" $CT_ID "* ]]; then
    pdm_die "CT_ID $CT_ID is in PVE_PROTECTED_VMIDS. Pick another id."
fi

pubkey_file="$(pdm_expand_path "$SSH_PUBKEY_PATH")"
[[ -f "$pubkey_file" ]] || pdm_die "SSH public key not found: $pubkey_file"
pubkey_b64="$(base64 -w0 < "$pubkey_file")"

pdm_log "Checking $PVE_HOST and creating CT $CT_ID if needed"
hostkey="$(pdm_ssh_hera "bash -s -- $(pdm_quote "$CT_ID" "$CT_HOSTNAME" "$CT_IP" "$CT_CIDR" "$CT_GATEWAY" "$CT_DNS" \
    "$CT_CORES" "$CT_MEMORY_MB" "$CT_SWAP_MB" "$CT_DISK_GB" "$CT_UNPRIVILEGED" "$CT_NESTING" "$CT_ONBOOT" \
    "$CT_TEMPLATE" "$PVE_STORAGE" "$PVE_TEMPLATE_STORAGE" "$PVE_BRIDGE" "$TIMEZONE" "$pubkey_b64" \
    "$PVE_NODE" "${PDM_CT_REBUILD_MARKER:-}")" <<'REMOTE'
set -euo pipefail
id=$1 name=$2 ip=$3 cidr=$4 gw=$5 dns=$6 cores=$7 mem=$8 swap=$9 disk=${10} unpriv=${11} nesting=${12}
onboot=${13} template=${14} storage=${15} tstorage=${16} bridge=${17} tz=${18} key_b64=${19}
node=${20} marker=${21}
log() { printf '[hera] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

# Ids are unique across the whole cluster, so check there.
[[ "$(hostname -s)" == "$node" ]] || die "Connected to the wrong node"
existing="$(pvesh get /cluster/resources --type vm --output-format json |
    python3 -c 'import json,sys; i=int(sys.argv[1]); print(" ".join(f"{r["type"]} {r.get("name","")} {r["node"]}" for r in json.load(sys.stdin) if r.get("vmid")==i))' "$id")"

if [[ -n "$existing" ]]; then
    read -r type ename enode <<< "$existing"
    [[ "$type" == "lxc" ]] || die "Id $id is a $type on $enode. Not touching it."
    [[ "$enode" == "$node" ]] || die "CT $id lives on node $enode, not here. Not touching it."
    [[ "$ename" == "$name" ]] || die "CT $id exists with hostname '$ename', not '$name'. Not touching it."
    [[ -z "$marker" ]] || die "CT $id must be free for a rebuild"
    log "CT $id ($name) already exists, skipping create"
else
    for _ in $(seq 1 10); do
        if ping -c2 -W1 "$ip" >/dev/null 2>&1; then die "$ip answers ping, something already uses it"; fi
        if ! ip neigh show to "$ip" dev "$bridge" | grep -q 'lladdr'; then break; fi
        if [[ -z "$marker" ]]; then die "$ip has a network neighbor"; fi
        sleep 3
    done
    if ip neigh show to "$ip" dev "$bridge" | grep -q 'lladdr'; then die "$ip has a network neighbor"; fi
    if grep -rqsF "ip=$ip/" /etc/pve/nodes/*/lxc /etc/pve/nodes/*/qemu-server; then
        die "$ip is already in another guest config"
    fi
    free_kb="$(pvesm status --storage "$storage" | awk 'NR==2 {print $6}')"
    (( free_kb / 1024 / 1024 > disk )) || die "Storage $storage has less than ${disk} GB free"

    if ! pveam list "$tstorage" | grep -q "vztmpl/$template"; then
        [[ -z "$marker" ]] || die "The rebuild requires the template to already be on $tstorage"
        log "Downloading template $template"
        pveam update >/dev/null
        pveam download "$tstorage" "$template"
    fi

    keyfile="$(mktemp)"
    trap 'rm -f "$keyfile"' EXIT
    printf '%s' "$key_b64" | base64 -d > "$keyfile"

    log "Creating CT $id"
    extra=()
    if [[ -n "$marker" ]]; then
        (( $(awk '/^MemAvailable:/ {print int($2 / 1024)}' /proc/meminfo) >= mem )) || die "Not enough free RAM"
        (( $(nproc) >= cores )) || die "Not enough CPU cores"
        extra+=(--description "$marker")
    fi
    pct create "$id" "$tstorage:vztmpl/$template" "${extra[@]}" \
        --hostname "$name" \
        --ostype debian \
        --unprivileged "$unpriv" \
        --features "nesting=$nesting" \
        --cores "$cores" \
        --memory "$mem" \
        --swap "$swap" \
        --rootfs "$storage:$disk" \
        --net0 "name=eth0,bridge=$bridge,ip=$ip/$cidr,gw=$gw" \
        --nameserver "$dns" \
        --onboot "$onboot" \
        --timezone "$tz" \
        --ssh-public-keys "$keyfile" >&2
fi

if [[ "$(pct status "$id")" != "status: running" ]]; then
    log "Starting CT $id"
    pct start "$id" >&2
fi
pct status "$id" >&2
# The real host key, read through hera, so the PC can trust it without a first-use prompt.
for _ in $(seq 1 15); do
    pct exec "$id" -- cat /etc/ssh/ssh_host_ed25519_key.pub 2>/dev/null && exit 0
    sleep 1
done
die "Could not read the CT host key"
REMOTE
)"

known="$(pdm_known_hosts)"
key_name="$(pdm_ct_host_key_name)"
key_only="$(awk '$1 == "ssh-ed25519" && $2 ~ /^[a-zA-Z0-9+/=]+$/ { print $1" "$2 }' <<< "$hostkey")"
[[ "$key_only" =~ ^ssh-ed25519\ [a-zA-Z0-9+/=]+$ ]] || pdm_die "Could not verify one CT host key"
if ! grep -qxF "$key_name $key_only" "$known" 2>/dev/null; then
    pdm_log "Saving the CT host key for $CT_IP in $known"
    ssh-keygen -R "$key_name" -f "$known" >/dev/null 2>&1 || true
    echo "$key_name $key_only" >> "$known"
fi

pdm_log "Waiting for SSH on $CT_IP"
for _ in $(seq 1 30); do
    if PDM_CT_USER=root PDM_CT_SSH_PORT=22 pdm_ssh_ct true 2>/dev/null || pdm_ssh_ct true 2>/dev/null; then
        pdm_log "CT $CT_ID is up at $CT_IP"
        exit 0
    fi
    sleep 2
done
pdm_die "CT $CT_ID started but SSH on $CT_IP did not answer"

#!/usr/bin/env bash
# Runs base.sh on the server. Run from your PC: bash infra/container/run-base.sh
# Login is Tailscale SSH. The first run is as root, later runs use the admin user it makes.
set -euo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_HOSTNAME CT_ADMIN_USER TIMEZONE ADMIN_INTERFACE DATA_DISK DATA_MOUNT DATA_BIND_DIRS
cf_ips=""
if [[ "${CLOUDFLARE_PROXY:-false}" == true ]]; then
    cf_ips="$(pdm_cloudflare_ips)"
    pdm_log "Websites take connections from Cloudflare only ($(wc -w <<< "$cf_ips") ranges)"
fi

envs="$(pdm_quote "TIMEZONE=$TIMEZONE" "CT_HOSTNAME=$CT_HOSTNAME" "CT_ADMIN_USER=$CT_ADMIN_USER" \
    "ADMIN_INTERFACE=$ADMIN_INTERFACE" "DATA_DISK=$DATA_DISK" "DATA_MOUNT=$DATA_MOUNT" "DATA_BIND_DIRS=$DATA_BIND_DIRS" "CLOUDFLARE_IPS=$cf_ips")"
script="$(dirname "$0")/base.sh"

if PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct true 2>/dev/null; then
    pdm_log "Running base.sh as $CT_ADMIN_USER with sudo"
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo env $envs bash -s" < "$script"
else
    pdm_log "Running base.sh as root (first run)"
    PDM_CT_USER=root pdm_ssh_ct "env $envs bash -s" < "$script"
fi
PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo -n true" ||
    pdm_die "Cannot log in as $CT_ADMIN_USER over Tailscale SSH. Allow that user in the Tailscale SSH rules."

#!/usr/bin/env bash
# Runs base.sh inside the container. Run from your PC: bash infra/container/run-base.sh
# First run logs in as root (key from pct create). After that root login is off, so it uses the admin user.
set -euo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER TIMEZONE CT_SUBNET CT_GATEWAY SSH_PORT GITEA_PUBLIC_PORT PORTAL_PUBLIC_PORT ADDIN_UPDATE_PORT

envs="$(pdm_quote "TIMEZONE=$TIMEZONE" "CT_ADMIN_USER=$CT_ADMIN_USER" "CT_SUBNET=$CT_SUBNET" "CT_GATEWAY=$CT_GATEWAY" "SSH_TRUSTED_IPS=${SSH_TRUSTED_IPS:-}" \
    "SSH_PORT=$SSH_PORT" "GITEA_PUBLIC_PORT=$GITEA_PUBLIC_PORT" "PORTAL_PUBLIC_PORT=$PORTAL_PUBLIC_PORT" "ADDIN_UPDATE_PORT=$ADDIN_UPDATE_PORT")"
script="$(dirname "$0")/base.sh"

if PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct true 2>/dev/null; then
    pdm_log "Running base.sh as $CT_ADMIN_USER with sudo"
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo env $envs bash -s" < "$script"
else
    pdm_log "Running base.sh as root (first run)"
    PDM_CT_USER=root PDM_CT_SSH_PORT=22 pdm_ssh_ct "env $envs bash -s" < "$script"
fi

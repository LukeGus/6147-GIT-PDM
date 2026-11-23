#!/usr/bin/env bash
# Rebuilds the portal's file index from the Git history, for recovery. Run from your PC:
#   bash portal/reindex.sh
# Stops the portal, indexes every commit again, then starts it. Releases, part numbers, uploads and activity stay.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER PORTAL_USER PORTAL_DIR PORTAL_DATA_DIR PORTAL_CONFIG_DIR

pdm_log "Rebuilding the portal index in the container"
PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo bash -c $(pdm_quote '
set -e
systemctl stop pdm-portal
trap "systemctl start pdm-portal" EXIT
runuser -u "$0" -- env HOME="$1" bash -c "set -a; . \"\$0\"; set +a; cd \"\$1\"; exec ./Pdm.Portal reindex --from-scratch" "$2" "$3/current"
' "$PORTAL_USER" "$PORTAL_DATA_DIR" "$PORTAL_CONFIG_DIR/portal.env" "$PORTAL_DIR")"
pdm_log "Done. The portal is running again."

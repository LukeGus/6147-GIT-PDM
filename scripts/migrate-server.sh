#!/usr/bin/env bash
# Moves all PDM data from an old server to the new one: the Gitea, portal and portal_test databases,
# Gitea repos and LFS, portal data (keys, previews, shop files) and the add-in feed.
# Usage: PDM_CONFIG=config/<new>.env bash scripts/migrate-server.sh config/<old>.env
# Safe to run again: every run copies the old server's data again and replaces the new server's.
# The old server's Gitea and portal are stopped and stay stopped, so nothing changes there after the copy.
# Run first on the new server: infra/container/run-base.sh and server/gitea/run-setup.sh.
# After it: server/gitea/admin-setup.sh, portal/run-deploy.sh and portal/web/run-deploy.sh.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/lib.sh"
[[ $# == 1 && -f "$1" ]] || pdm_die "Usage: migrate-server.sh config/<old server>.env"
from="$1"

keys=(GITEA_DATA_DIR PORTAL_DATA_DIR ADDIN_UPDATE_DIR GITEA_DB_NAME GITEA_DB_USER PORTAL_DB_NAME PORTAL_DB_USER
    PORTAL_TEST_DB_NAME PORTAL_TEST_DB_USER GITEA_USER PORTAL_USER GITEA_CONFIG_DIR GITEA_INTERNAL_PORT POSTGRES_PORT)
pdm_load_config "$from"
pdm_require CT_IP CT_ADMIN_USER "${keys[@]}"
declare -A old
for k in "${keys[@]}"; do old[$k]="${!k}"; done
old_ip="$CT_IP"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER DATA_MOUNT "${keys[@]}"
for k in "${keys[@]}"; do
    [[ "${old[$k]}" == "${!k}" ]] || pdm_die "$k differs between $from and $PDM_CONFIG_FILE. This script needs them equal."
done
[[ "$old_ip" != "$CT_IP" ]] || pdm_die "Old and new server are the same ($CT_IP)"

src() { (pdm_load_config "$from"; PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"); }
dst() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }
stage="$DATA_MOUNT/move"
dirs=("${GITEA_DATA_DIR#/}" "${PORTAL_DATA_DIR#/}" "${ADDIN_UPDATE_DIR#/}")

pdm_log "Stopping Gitea and the portal on the old server ($old_ip) and dumping the databases"
src "sudo bash -s" <<EOF
set -euo pipefail
systemctl stop pdm-portal gitea
systemctl disable pdm-portal gitea >/dev/null 2>&1
d=/var/tmp/pdm-move
rm -rf "\$d"; install -d -m 700 "\$d"
for db in $GITEA_DB_NAME $PORTAL_DB_NAME $PORTAL_TEST_DB_NAME; do
    runuser -u postgres -- pg_dump -p $POSTGRES_PORT -Fc -d "\$db" > "\$d/\$db.dump"
done
cd /
find ${dirs[*]} var/tmp/pdm-move -type f ! -name manifest.sha256 -print0 | xargs -0 sha256sum > "\$d/manifest.sha256"
echo "\$(wc -l < "\$d/manifest.sha256") files, \$(du -sch ${dirs[*]} "\$d" | tail -1 | cut -f1)" >&2
EOF

pdm_log "Copying to the new server ($CT_IP). This takes a while."
src "sudo tar -C / -cf - var/tmp/pdm-move ${dirs[*]}" |
    dst "sudo bash -c $(pdm_quote 'rm -rf "$1"; install -d -m 700 "$1"; tar -C "$1" -xf -' _ "$stage")"

pdm_log "Restoring on the new server"
envs="$(pdm_quote "STAGE=$stage" "DIRS=${dirs[*]}" "GITEA_DB_NAME=$GITEA_DB_NAME" "GITEA_DB_USER=$GITEA_DB_USER" \
    "PORTAL_DB_NAME=$PORTAL_DB_NAME" "PORTAL_DB_USER=$PORTAL_DB_USER" "PORTAL_TEST_DB_NAME=$PORTAL_TEST_DB_NAME" \
    "PORTAL_TEST_DB_USER=$PORTAL_TEST_DB_USER" "GITEA_USER=$GITEA_USER" "PORTAL_USER=$PORTAL_USER" \
    "PORTAL_DATA_DIR=$PORTAL_DATA_DIR" "GITEA_DATA_DIR=$GITEA_DATA_DIR" "GITEA_CONFIG_DIR=$GITEA_CONFIG_DIR" \
    "GITEA_INTERNAL_PORT=$GITEA_INTERNAL_PORT" "POSTGRES_PORT=$POSTGRES_PORT")"
dst "sudo env $envs bash -s" < "$here/migrate-restore.sh"
pdm_log "Data moved. Next: bash server/gitea/admin-setup.sh, then bash portal/run-deploy.sh and bash portal/web/run-deploy.sh"

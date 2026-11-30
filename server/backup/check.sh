#!/usr/bin/env bash
# Checks the backups from your PC. Run: bash server/backup/check.sh [--restore]
# --restore also runs the full restore test and the lock test now (the server does both every month).
set -uo pipefail
source "$(dirname "$0")/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }

for t in pdm-backup.timer pdm-backup-check.timer; do
    if ct "systemctl is-active --quiet $t"; then ok "$t is on"; else fail "$t is not on"; fi
done
if ct "sudo pdm-backup status"; then ok "last backup is recent"; else fail "no recent backup"; fi
if [[ "${1:-}" == "--restore" ]]; then
    if ct "sudo pdm-backup check"; then ok "restore test passed"; else fail "restore test"; fi
    if ct "sudo pdm-backup lock-test"; then ok "lock test passed"; else fail "lock test"; fi
fi

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

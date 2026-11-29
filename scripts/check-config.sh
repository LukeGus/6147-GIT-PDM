#!/usr/bin/env bash
# Checks the config and the secrets file names. Prints OK or FAIL per check.
# Usage: scripts/check-config.sh [config file]   (default: $PDM_CONFIG or config/vultr.env)
set -uo pipefail
# shellcheck source=scripts/lib.sh
source "$(dirname "$0")/lib.sh"

mapfile -t SECRET_NAMES < <(pdm_secret_names)

pdm_load_config "${1:-}"
echo "Config: $PDM_CONFIG_FILE"
pdm_check_config
fails=$?

secrets="$(pdm_secrets_file)"
if [[ -f "$secrets" ]]; then
    missing=()
    for n in "${SECRET_NAMES[@]}"; do pdm_secret_defined "$n" || missing+=("$n"); done
    if ((${#missing[@]} == 0)); then
        echo "OK    secrets file has all names"
    else
        echo "FAIL  secrets file is missing: ${missing[*]}"
        fails=$((fails + 1))
    fi
else
    echo "FAIL  secrets file not found: $secrets"
    fails=$((fails + 1))
fi

if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$((fails > 0))"

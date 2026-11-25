#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/lib.sh"
pdm_load_config
pdm_require CT_IP CT_HOSTNAME CT_ADMIN_USER ADDIN_UPDATE_DIR ADDIN_CA_FILE

target="$(pdm_quote "$CT_HOSTNAME" "$CT_IP")"
pdm_ssh_ct "bash -s -- $target" <<'EOF'
set -euo pipefail
[[ "$(hostname -s)" == "$1" ]]
ip -4 -o addr show | awk -v expected="$2" '{ split($4, addr, "/"); if (addr[1] == expected) found=1 } END { exit !found }'
EOF

if [[ "${1:-}" == --ca ]]; then
    pdm_ssh_ct "sudo cat -- $(pdm_quote "$ADDIN_CA_FILE")"
    exit
fi

version="${1:-}"
package_dir="${2:-}"
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || pdm_die "Use a version like 0.9.0."
[[ -d "$package_dir" ]] || pdm_die "Package folder not found."
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cp "$here/publish-addin-in-container.sh" "$work/"
cp "$package_dir/6147-PDM-$version-Setup.exe" "$package_dir/6147-PDM-$version-Machine.msi" "$package_dir/6147-PDM-$version.msi" "$work/"
pdm_write_env "$work/env.sh" ADDIN_UPDATE_DIR
pdm_ct_run_dir "$work" publish-addin-in-container.sh "$version"

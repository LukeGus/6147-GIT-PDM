#!/usr/bin/env bash
# Update the Field and KoP destination and remove empty legacy roots.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG VAULT_REPO VAULT_BRANCH GITEA_ADMIN_USER FIELD_KOP_SUBSYSTEM FIELD_KOP_FOLDER SEASON LIBRARY_FOLDER ADDIN_TEMPLATES_DIR
repo="${1:-$VAULT_REPO}"
token="$(pdm_secret GITEA_ADMIN_TOKEN)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
g() { gitea_git "$GITEA_ADMIN_USER" "$token" -C "$work/vault" "$@"; }
GIT_LFS_SKIP_SMUDGE=1 gitea_git "$GITEA_ADMIN_USER" "$token" clone -q --branch "$VAULT_BRANCH" \
    "${GITEA_URL}$GITEA_ORG/$repo.git" "$work/vault"
settings=".pdm/settings.json"
field="${FIELD_KOP_FOLDER//@SEASON@/$SEASON}"
old="$(jq -er --arg code "$FIELD_KOP_SUBSYSTEM" '.subsystems[] | select(.code == $code) | .folder' "$work/vault/$settings")"
roots=("Library" "Templates" "02 Field and KoP")
if [[ "$old" != "$field" && "$old" == "$SEASON/Robot/"* ]]; then roots+=("$old"); fi
for root in "${roots[@]}"; do
    [[ "${root,,}" != "${LIBRARY_FOLDER,,}" && "${root,,}" != "${ADDIN_TEMPLATES_DIR,,}" ]] || continue
    while IFS= read -r -d '' path; do
        [[ "${path##*/}" == README.txt ]] || pdm_die "Legacy folder holds a file that needs review: $path"
        g rm -- "$path"
    done < <(g ls-files -z -- "$root/")
done
if [[ "$old" != "$field" ]]; then
    jq --arg code "$FIELD_KOP_SUBSYSTEM" --arg dir "$field"         '(.subsystems[] | select(.code == $code) | .folder) = $dir' "$work/vault/$settings" > "$work/settings"
    cp "$work/settings" "$work/vault/$settings"
    g add -- "$settings"
fi
if ! g diff --cached --quiet; then
    g commit -qm "Organize the vault library and season folders"
    g push -o pdm-maintenance origin "HEAD:$VAULT_BRANCH"
fi

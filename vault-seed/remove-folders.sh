#!/usr/bin/env bash
# Removes empty vault folders (folders that only hold README.txt files) and pushes.
# Stops without changing anything if a folder holds any other file.
# Run from your PC:  bash vault-seed/remove-folders.sh [--repo NAME] FOLDER...
# Example:           bash vault-seed/remove-folders.sh "2027/KoP" "2027/Offseason"
# Safe to run again: folders that are already gone are skipped.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG VAULT_REPO VAULT_BRANCH GITEA_ADMIN_USER

REPO="$VAULT_REPO"
if [[ "${1:-}" == --repo ]]; then REPO="${2:-}"; shift 2 || true; fi
[[ -n "$REPO" && $# -gt 0 ]] || pdm_die "Usage: remove-folders.sh [--repo NAME] FOLDER..."
TOKEN="$(pdm_secret GITEA_ADMIN_TOKEN)"
remote="${GITEA_URL}$GITEA_ORG/$REPO.git"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
g() { gitea_git "$GITEA_ADMIN_USER" "$TOKEN" -C "$work/vault" -c core.safecrlf=false "$@"; }

GIT_LFS_SKIP_SMUDGE=1 gitea_git "$GITEA_ADMIN_USER" "$TOKEN" clone -q "$remote" "$work/vault" 2>/dev/null ||
    pdm_die "Could not clone $remote"

remove=() others=()
for folder in "$@"; do
    folder="${folder%/}"
    while IFS= read -r -d '' p; do
        if [[ "${p##*/}" == README.txt ]]; then remove+=("$p"); else others+=("$p"); fi
    done < <(g ls-files -z -- "$folder/")
done
((${#others[@]} == 0)) || pdm_die "These folders are not empty, nothing was changed: ${others[*]}"
if ((${#remove[@]} == 0)); then
    echo "Nothing to remove. The folders are already gone."
    exit 0
fi
for p in "${remove[@]}"; do echo "Removing: $p"; done
g rm -q -- "${remove[@]}" || pdm_die "git rm failed"
g commit -q -m "Remove empty folders: $*" || pdm_die "git commit failed"
out="$(g push -o pdm-maintenance -o pdm-archive origin "HEAD:$VAULT_BRANCH" 2>&1)" ||
    pdm_die "Push failed: $(tr -d '\r' <<< "$out" | grep -v '^remote: *$' | tail -8)"
echo "Pushed $(g rev-parse --short HEAD)."

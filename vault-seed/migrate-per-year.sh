#!/usr/bin/env bash
# One time move of the vault from the first G4 layout (00 Templates, 01 Library, 02 Field and KoP,
# "<season> Robot", Prototypes, Offseason, Archive) to the per year layout (Library, <season>/Field, KoP,
# Robot, Offseason). Only removes the old one-line README.txt files and fixes the subsystem folders in
# .pdm/settings.json, then runs push-seed.sh to add the new folders.
# Stops without changing anything if the old folders hold any other file (CAD must be moved in SOLIDWORKS).
# Run from your PC:  bash vault-seed/migrate-per-year.sh [repo]   Safe to run again.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG VAULT_REPO VAULT_BRANCH GITEA_ADMIN_USER SEASON

REPO="${1:-$VAULT_REPO}"
TOKEN="$(pdm_secret GITEA_ADMIN_TOKEN)"
remote="${GITEA_URL}$GITEA_ORG/$REPO.git"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
g() { gitea_git "$GITEA_ADMIN_USER" "$TOKEN" -C "$work/vault" -c core.safecrlf=false "$@"; }

OLD_TOPS=("00 Templates" "01 Library" "02 Field and KoP" "$SEASON Robot" Prototypes Offseason Archive)
OLD_FILES=("00 Templates/README.txt" "01 Library/README.txt" "01 Library/COTS/README.txt"
    "01 Library/Hardware/README.txt" "01 Library/Electronics/README.txt" "02 Field and KoP/README.txt"
    "$SEASON Robot/README.txt" "$SEASON Robot/000 Robot/README.txt" "$SEASON Robot/DT Drivetrain/README.txt"
    "$SEASON Robot/IN Intake/README.txt" Prototypes/README.txt Offseason/README.txt Archive/README.txt)

GIT_LFS_SKIP_SMUDGE=1 gitea_git "$GITEA_ADMIN_USER" "$TOKEN" clone -q "$remote" "$work/vault" 2>/dev/null ||
    pdm_die "Could not clone $remote"

others=() remove=()
while IFS= read -r -d '' p; do
    for top in "${OLD_TOPS[@]}"; do
        [[ "$p" == "$top/"* ]] || continue
        if printf '%s\n' "${OLD_FILES[@]}" | grep -qxF -- "$p"; then remove+=("$p"); else others+=("$p"); fi
    done
done < <(g ls-files -z)
((${#others[@]} == 0)) || pdm_die "The old folders hold other files, nothing was changed: ${others[*]}"

s=".pdm/settings.json"
fix_settings=0
if [[ -f "$work/vault/$s" ]] && grep -qF "\"$SEASON Robot/" "$work/vault/$s"; then
    sed -i "s#\"$SEASON Robot/#\"$SEASON/Robot/#g" "$work/vault/$s"
    fix_settings=1
fi

if ((${#remove[@]} == 0 && fix_settings == 0)); then
    echo "Already moved. Nothing to do."
else
    for p in "${remove[@]}"; do echo "Removing: $p"; done
    ((fix_settings)) && echo "Fixing subsystem folders in $s"
    ((${#remove[@]})) && { g rm -q -- "${remove[@]}" || pdm_die "git rm failed"; }
    ((fix_settings)) && g add -- "$s"
    g commit -q -m "Move to the per year folder layout" || pdm_die "git commit failed"
    out="$(g push -o pdm-maintenance -o pdm-archive origin "HEAD:$VAULT_BRANCH" 2>&1)" ||
        pdm_die "Push failed: $(tr -d '\r' <<< "$out" | grep -v '^remote: *$' | tail -8)"
    echo "Pushed $(g rev-parse --short HEAD)."
fi
bash "$here/push-seed.sh" "$REPO"

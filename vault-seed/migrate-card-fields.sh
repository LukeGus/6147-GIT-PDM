#!/usr/bin/env bash
# Moves a vault to the smaller data card: Description becomes Name, and Vendor, Vendor PN, Finish and Notes go away.
# Takes the property list, numbering.fileName and the Process list from the seed, keeps the vault's own season and
# subsystems, replaces the settings schema with the seed's, and renames Description to Name on every meta file.
# Run from your PC:  bash vault-seed/migrate-card-fields.sh [repo]   (default VAULT_REPO)
# Safe to run again: nothing is pushed when the vault already matches.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG VAULT_REPO VAULT_BRANCH GITEA_ADMIN_USER

REPO="${1:-$VAULT_REPO}"
ADMIN="$GITEA_ADMIN_USER"
TOKEN="$(pdm_secret GITEA_ADMIN_TOKEN)"
remote="${GITEA_URL}$GITEA_ORG/$REPO.git"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
g() { gitea_git "$ADMIN" "$TOKEN" -C "$work/vault" -c core.safecrlf=false -c core.autocrlf=false "$@"; }

bash "$here/render.sh" "$work/seed" >/dev/null || pdm_die "Could not render the seed"
GIT_LFS_SKIP_SMUDGE=1 gitea_git "$ADMIN" "$TOKEN" clone -q "$remote" "$work/vault" 2>"$work/clone.err" ||
    pdm_die "Could not clone $remote: $(tr -d '\r' < "$work/clone.err" | head -3)"

settings="$work/vault/.pdm/settings.json"
[[ -f "$settings" ]] || pdm_die "$REPO has no .pdm/settings.json"
jq --slurpfile seed "$work/seed/.pdm/settings.json" '
    .properties = $seed[0].properties
    | .numbering.fileName = $seed[0].numbering.fileName
    | .lists.Process = $seed[0].lists.Process
    | del(.lists.Vendor)' "$settings" > "$work/settings.json" || pdm_die "Could not change the settings"
cp "$work/settings.json" "$settings"
cp "$work/seed/.pdm/schema/settings.schema.json" "$work/vault/.pdm/schema/settings.schema.json"

renamed=0
while IFS= read -r -d '' f; do
    jq -e '.properties | has("Description") and (has("Name") | not)' "$f" >/dev/null 2>&1 || continue
    jq '.properties = (.properties | with_entries(if .key == "Description" then .key = "Name" else . end) | to_entries | sort_by(.key | ascii_downcase) | from_entries)' \
        "$f" > "$work/meta.json" || pdm_die "Could not change $f"
    cp "$work/meta.json" "$f"
    renamed=$((renamed + 1))
done < <(find "$work/vault/.pdm/meta" -name '*.json' -print0 2>/dev/null)

g add -A .pdm || pdm_die "Could not stage the changes"
if g diff --cached --quiet; then
    pdm_log "$REPO already has the new data card fields. Nothing to do."
    exit 0
fi
g commit -q -m "Smaller data card: Name in place of Description, no Vendor, Vendor PN, Finish or Notes" || pdm_die "Could not commit"
g push -q -o pdm-maintenance origin "HEAD:$VAULT_BRANCH" 2>"$work/push.err" ||
    pdm_die "Push refused: $(grep '^remote:' "$work/push.err" | head -5)"
pdm_log "Updated $REPO: settings, schema, and $renamed data cards."

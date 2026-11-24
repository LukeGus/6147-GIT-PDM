#!/usr/bin/env bash
# Copies the seed (vault-seed/content) into OUT_DIR with values from config filled in:
#   @SEASON@ in names and text becomes SEASON, and settings.json gets TEAM_NUMBER, SEASON and PART_NUMBER_FORMAT.
# Use: bash vault-seed/render.sh OUT_DIR   (OUT_DIR must be empty or missing)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
pdm_load_config
pdm_require TEAM_NUMBER SEASON PART_NUMBER_FORMAT ADDIN_TEMPLATES_DIR LIBRARY_SUBSYSTEM LIBRARY_FOLDER FIELD_KOP_SUBSYSTEM FIELD_KOP_FOLDER

out="${1:-}"
[[ -n "$out" ]] || pdm_die "Usage: render.sh OUT_DIR"
[[ ! -e "$out" || -z "$(ls -A "$out")" ]] || pdm_die "$out is not empty"
mkdir -p "$out"

src="$here/content"
while IFS= read -r -d '' f; do
    rel="${f#"$src"/}"
    rendered="${rel//@SEASON@/$SEASON}"
    rendered="${rendered//@LIBRARY_FOLDER@/$LIBRARY_FOLDER}"
    rendered="${rendered//@FIELD_KOP_FOLDER@/$FIELD_KOP_FOLDER}"
    [[ "$rel" != "00 Templates/"* ]] || rendered="$ADDIN_TEMPLATES_DIR/${rel#*/}"
    dest="$out/$rendered"
    mkdir -p "$(dirname "$dest")"
    sed -e 's/\r$//' -e "s/@SEASON@/$SEASON/g" "$f" > "$dest"
done < <(find "$src" -type f -print0)
cp "$here/templates"/6147* "$out/$ADDIN_TEMPLATES_DIR/"

# sed keeps the hand-made layout of settings.json; jq checks the result.
s="$out/.pdm/settings.json"
fmt="$(sed 's/[&|\\]/\\&/g' <<< "$PART_NUMBER_FORMAT")"
sed -i -E -e "s|^(  \"team\": )[0-9]+,|\1$TEAM_NUMBER,|" -e "s|^(  \"season\": )[0-9]+,|\1$SEASON,|" \
    -e "s|^(    \"format\": )\"[^\"]*\",|\1\"$fmt\",|" "$s"
jq -e --argjson team "$TEAM_NUMBER" --argjson season "$SEASON" --arg fmt "$PART_NUMBER_FORMAT" \
    '.team == $team and .season == $season and .numbering.format == $fmt' "$s" >/dev/null ||
    pdm_die "Could not fill team, season and number format into settings.json"
jq --arg lb "$LIBRARY_SUBSYSTEM" --arg lf "$LIBRARY_FOLDER" --arg fk "$FIELD_KOP_SUBSYSTEM" --arg ff "${FIELD_KOP_FOLDER//@SEASON@/$SEASON}" '
    .subsystems |= map(if .code == "@LIBRARY_SUBSYSTEM@" then .code = $lb | .folder = $lf
    elif .code == "@FIELD_KOP_SUBSYSTEM@" then .code = $fk | .folder = $ff else . end)
' "$s" > "$s.tmp"
mv "$s.tmp" "$s"
if grep -rlq --include='*.json' --include='*.txt' '@SEASON@' "$out"; then pdm_die "A @SEASON@ token was left in $out"; fi

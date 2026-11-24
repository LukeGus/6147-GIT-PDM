#!/usr/bin/env bash
# Checks the vault seed on this PC, no server needed. Prints OK or FAIL per check.
# Run: bash vault-seed/test-seed.sh   (needs git, git-lfs, jq and npx for the JSON Schema checks)
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
pdm_load_config
pdm_require LIBRARY_FOLDER
pdm_require AJV_CLI_VERSION SEASON ADDIN_TEMPLATES_DIR

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
check() { local label="$1"; shift; if "$@" >/dev/null 2>&1; then ok "$label"; else fail "$label"; fi; }
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
seed="$work/seed"

# Every type from DESIGN.md that must be LFS and lockable.
EXTS=(sldprt sldasm slddrw slddrt drwdot prtdot asmdot sldmat sldbomtbt sldlfp step stp iges igs x_t x_b stl 3mf dxf dwg pdf png jpg glb zip)

echo "== Render"
if bash "$here/render.sh" "$seed"; then ok "seed renders with config values"; else fail "seed renders"; echo "$fails check(s) failed"; exit 1; fi
check "folder '$SEASON' exists" test -d "$seed/$SEASON"
for file in "6147 Part.prtdot" "6147 Assembly.asmdot" "6147 Drawing.drwdot" \
    "6147 ANSI A.slddrt" "6147 BOM.sldbomtbt" "6147 Materials.sldmat"; do
    check "$file renders without changes" cmp "$here/templates/$file" "$seed/$ADDIN_TEMPLATES_DIR/$file"
done

echo "== JSON Schemas (ajv-cli $AJV_CLI_VERSION, draft 2020-12)"
# strictRequired is an ajv lint that does not allow "required" inside if, then and not, so it is off.
ajv() { npx -y "ajv-cli@$AJV_CLI_VERSION" "$@" --spec=draft2020 --strict=true --strict-required=false --all-errors; }
s_schema="$seed/.pdm/schema/settings.schema.json"
m_schema="$seed/.pdm/schema/meta.schema.json"
check "settings schema compiles" ajv compile -s "$s_schema"
check "meta schema compiles" ajv compile -s "$m_schema"
check "settings.json is valid" ajv validate -s "$s_schema" -d "$seed/.pdm/settings.json"
for f in "$here"/tests/meta-good/*.json; do
    check "meta example $(basename "$f") is valid" ajv validate -s "$m_schema" -d "$f"
done
for f in "$here"/tests/meta-bad/*.json; do
    if ajv validate -s "$m_schema" -d "$f" >/dev/null 2>&1; then fail "bad meta $(basename "$f") was accepted"; else ok "bad meta $(basename "$f") is refused"; fi
done
bad_settings() {
    jq "$2" "$seed/.pdm/settings.json" > "$work/bad.json"
    if ajv validate -s "$s_schema" -d "$work/bad.json" >/dev/null 2>&1; then fail "bad settings ($1) was accepted"; else ok "bad settings ($1) is refused"; fi
}
bad_settings "list property without a list" '(.properties[] | select(.type == "list")) |= del(.list)'
bad_settings "text property with a list" '(.properties[] | select(.name == "Notes")) += {list: "Vendor"}'
bad_settings "three letter subsystem code" '.subsystems[0].code = "DTX"'
bad_settings "folder with a backslash" '.subsystems[0].folder = "2027\\Robot\\DT Drivetrain"'
bad_settings "no Vendor list" 'del(.lists.Vendor)'
bad_settings "duplicate list value" '.lists.Process += ["Lathe"]'
bad_settings "unknown key" '.colour = "blue"'
bad_settings "number format without {seq4}" '.numbering.format = "{team}-{sub}"'

echo "== Settings cross checks"
S="$seed/.pdm/settings.json"
check "subsystem codes are unique" jq -e '[.subsystems[].code] | length == (unique | length)' "$S"
check "subsystem folders are unique" jq -e '[.subsystems[].folder | ascii_downcase] | length == (unique | length)' "$S"
check "property names are unique" jq -e '[.properties[].name | ascii_downcase] | length == (unique | length)' "$S"
check "list properties point to a list that exists" jq -e '.lists as $l | all(.properties[] | select(.type == "list"); $l[.list] != null)' "$S"
check "first revision letter is not skipped" jq -e '.revisions.first as $f | (.revisions.skip | index($f)) == null' "$S"
check "season in settings is $SEASON" jq -e --argjson s "$SEASON" '.season == $s' "$S"
missing=""
while IFS= read -r folder; do
    [[ -d "$seed/$folder" ]] || missing+=" $folder"
done < <(jq -r '.subsystems[].folder' "$S" | tr -d '\r')
if [[ -z "$missing" ]]; then ok "every subsystem folder exists in the seed"; else fail "subsystem folders missing:$missing"; fi

echo "== Folders"
bad=""
while IFS= read -r -d '' d; do
    rel="${d#"$seed"}"
    rel="${rel#/}"
    [[ "$rel" == .pdm || "$rel" == .pdm/schema ]] && continue
    r="$d/README.txt"
    if [[ ! -f "$r" ]] || [[ "$(wc -l < "$r")" -ne 1 ]] || [[ -z "$(tr -d '[:space:]' < "$r")" ]]; then bad+=" '${rel:-.}'"; fi
done < <(find "$seed" -type d -print0)
if [[ -z "$bad" ]]; then ok "every folder has a one-line README.txt"; else fail "folders without a one-line README.txt:$bad"; fi
for d in "$LIBRARY_FOLDER/Hardware" "$LIBRARY_FOLDER/Electronics" "$SEASON/Field" "$SEASON/KoP" "$SEASON/Robot/000 Robot" "$SEASON/Offseason" .pdm/meta .pdm/schema; do
    check "folder $d exists" test -d "$seed/$d"
done
if grep -rlF , --include=README.txt "$seed" >/dev/null; then fail "a README.txt has a comma"; else ok "no commas in README.txt files"; fi
if grep -rlF -e $'\xe2\x80\x93' -e $'\xe2\x80\x94' "$seed" "$here" >/dev/null 2>&1; then fail "an em or en dash is in the seed"; else ok "no em or en dash in the seed"; fi

echo "== .gitattributes and .gitignore (in a scratch repo, case sensitive like the server)"
r="$work/repo"
git init -q "$r" && cp -r "$seed/." "$r/"
attr() { git -C "$r" -c core.ignorecase=false check-attr "$@"; }
bad=""
for e in "${EXTS[@]}"; do
    upper="${e^^}"
    mixed="${e^}"
    for name in "a/Part.$e" "a/Part.$upper" "a/Part.$mixed"; do
        got="$(attr filter diff merge text lockable -- "$name" | awk -F': ' '{printf "%s ", $3}')"
        [[ "$got" == "lfs lfs lfs unset set " ]] || bad+=" $name($got)"
    done
done
if [[ -z "$bad" ]]; then ok "all ${#EXTS[@]} CAD types are LFS, binary and lockable in lower, UPPER and Mixed case"; else fail "wrong attributes:$bad"; fi
n="$(grep -c 'filter=lfs' "$r/.gitattributes")"
check "exactly ${#EXTS[@]} LFS patterns ($n found)" test "$n" -eq "${#EXTS[@]}"
for name in ".pdm/settings.json" ".pdm/meta/$SEASON/Robot/DT Drivetrain/6147-27-DT-0104 Bracket.SLDPRT.json" "README.txt"; do
    got="$(attr filter lockable text -- "$name" | awk -F': ' '{printf "%s ", $3}')"
    if [[ "$got" == "unspecified unspecified "* && "$got" != *"unset "* ]]; then ok "$name is plain text, not LFS"; else fail "$name attributes: $got"; fi
done
check ".pdm json files use LF line endings" bash -c "git -C $(pdm_quote "$r") check-attr eol -- .pdm/settings.json | grep -q 'eol: lf'"
tracked="$(cd "$r" && git lfs track 2>/dev/null)"
lockable_n="$(grep -c '\[lockable\]' <<< "$tracked")"
check "git lfs track lists ${#EXTS[@]} lockable patterns ($lockable_n found)" test "$lockable_n" -eq "${#EXTS[@]}"
for name in '~$Bracket.SLDPRT' 'Bracket.swbak' 'Bracket.SLDPRT.bak' 'Thumbs.db' 'desktop.ini' "a/b/~\$Drive.SLDASM"; do
    check "$name is ignored" git -C "$r" check-ignore -q --no-index -- "$name"
done
for name in 'Bracket.SLDPRT' '.pdm/settings.json' 'README.txt'; do
    if git -C "$r" check-ignore -q --no-index -- "$name"; then fail "$name is ignored"; else ok "$name is not ignored"; fi
done

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

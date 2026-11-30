#!/usr/bin/env bash
# Fills the portal test repo (PORTAL_TEST_REPO, never the vault) with sample data for the Playwright tests and screenshots:
# an intake assembly with parts and a drawing, two check-ins of history, a deleted part, previews, releases with shop
# files, and check outs by two people. Remakes the repo each run, so it is safe to run again.
# Run from your PC: bash portal/web/e2e/seed.sh
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_with_test_accounts "$@"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG PORTAL_URL PORTAL_TEST_REPO VAULT_BRANCH PORTAL_INTERNAL_PORT GITEA_TEST_USER_A GITEA_BOT_USER \
    PORTAL_E2E_USER SEASON TEAM_NUMBER VAULT_REPO CT_IP CT_ADMIN_USER PORTAL_DB_NAME ADDIN_VERSION LIBRARY_FOLDER LIBRARY_SUBSYSTEM

TR="$PORTAL_TEST_REPO"
YY="${SEASON: -2}"
admin_token="$(pdm_secret GITEA_ADMIN_TOKEN)"
apw="$(pdm_secret GITEA_TEST_A_PASSWORD)"
epw="$(pdm_secret PORTAL_E2E_PASSWORD)"
work="$(mktemp -d)"
trap 'gitea_auth_clear; rm -rf "$work"' EXIT

# Portal API as pdm-admin. The token goes through a curl config on stdin, never the command line.
P="${PORTAL_URL}api"
papi() {
    local method="$1" path="$2"
    shift 2
    curl -sS -f -X "$method" -K - "$@" "$P$path" <<< "header = \"Authorization: Bearer $admin_token\""
}

[[ "$TR" != "$VAULT_REPO" ]] || pdm_die "PORTAL_TEST_REPO must not be the vault"
pdm_log "Remaking $GITEA_ORG/$TR"
gitea_auth_token "$admin_token"
gitea_api DELETE "/repos/$GITEA_ORG/$TR"
[[ "$API_CODE" == 204 || "$API_CODE" == 404 ]] || pdm_die "Could not delete the old test repo ($API_CODE)"

# The portal keeps releases on purpose, even when history is rewritten. For the test repo that would make the
# same sample parts look released again, so clear everything the portal knows about it.
PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo -u postgres psql -q -v ON_ERROR_STOP=1 -v repo=$(pdm_quote "$TR") -d $(pdm_quote "$PORTAL_DB_NAME")" <<'SQL' \
    || pdm_die "Could not clear the portal data for the test repo"
BEGIN;
DELETE FROM file_references WHERE version_id IN (SELECT id FROM file_versions WHERE repo = :'repo');
DELETE FROM file_versions WHERE repo = :'repo';
DELETE FROM releases WHERE repo = :'repo';
DELETE FROM files WHERE repo = :'repo';
DELETE FROM commits WHERE repo = :'repo';
DELETE FROM repo_settings WHERE repo = :'repo';
DELETE FROM locks WHERE repo = :'repo';
DELETE FROM activity WHERE repo = :'repo';
DELETE FROM library_requests WHERE repo = :'repo';
DELETE FROM index_state WHERE repo = :'repo';
COMMIT;
SQL
gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$TR" --arg b "$VAULT_BRANCH" \
    '{name: $r, description: "Sample data for the portal web tests, made by portal/web/e2e/seed.sh", private: true, auto_init: false, default_branch: $b}')"
gitea_api_ok PUT "/repos/$GITEA_ORG/$TR/collaborators/$GITEA_TEST_USER_A" '{"permission": "write"}'
gitea_api_ok PUT "/repos/$GITEA_ORG/$TR/collaborators/$GITEA_BOT_USER" '{"permission": "read"}'
gitea_api_ok POST "/repos/$GITEA_ORG/$TR/hooks" "$(SECRET="$(pdm_secret WEBHOOK_SECRET)" jq -n \
    --arg u "http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/hooks/gitea" --arg b "$VAULT_BRANCH" \
    '{type: "gitea", active: true, events: ["push"], branch_filter: $b, config: {url: $u, content_type: "json", secret: env.SECRET}}')"
bash "$PDM_ROOT/server/hooks/install-hook.sh" "$TR" >/dev/null

node "$here/make-files.mjs" "$work/files" >/dev/null
bash "$PDM_ROOT/vault-seed/render.sh" "$work/repo" >/dev/null

DIR="$SEASON/Robot/Intake"
N() { printf '%s-%s-IN-%s' "$TEAM_NUMBER" "$YY" "$1"; }

# Writes a CAD stand-in (random bytes, stored by LFS) and its data card.
cad() {
    local name="$1" number="$2" kind="$3" props="$4" configs="$5" refs="$6"
    local path="$DIR/$name"
    mkdir -p "$work/repo/$DIR" "$work/repo/.pdm/meta/$DIR"
    head -c 6000 /dev/urandom > "$work/repo/$path"
    jq -n --arg p "$path" --arg n "$number" --arg k "$kind" --argjson props "$props" --argjson c "$configs" --argjson r "$refs" \
        '{schemaVersion: 1, path: $p, number: $n, kind: $k, swVersion: 2026, properties: ($props + {Number: $n, Revision: "A"}), configurations: $c, references: $r}' \
        > "$work/repo/.pdm/meta/$path.json"
}
props() { jq -n --arg d "$1" --arg v "${2:-}" '{Name: $d, Designer: "pdm-test-a", Subsystem: "IN"}'; }
cfg() { jq -n --arg p "$1" --arg m "$2" '[{name: "Default", properties: {Process: $p, Material: $m}}]'; }

ASM="$(N 0100) Intake.SLDASM"
PLATE="$(N 0101) Side Plate.SLDPRT"
ROLLER="$(N 0102) Roller.SLDPRT"
BRACKET="$(N 0103) Motor Bracket.SLDPRT"
SHAFT="$(N 0104) Hex Shaft.SLDPRT"
SPACER="$(N 0105) Old Spacer.SLDPRT"
DRAWING="$(N 0101) Side Plate.SLDDRW"

cad "$PLATE" "$(N 0101)" part "$(props "Side Plate")" "$(cfg "CNC router" "6061-T6")" '[]'
cad "$ROLLER" "$(N 0102)" part "$(props "Roller")" "$(cfg "Lathe" "Polycarbonate")" '[]'
cad "$BRACKET" "$(N 0103)" part "$(props "Motor Bracket")" "$(cfg "3D print" "PETG")" '[]'
cad "$SHAFT" "$(N 0104)" part "$(props "Hex Shaft" "WCP")" "$(cfg "COTS" "7075-T6")" '[]'
cad "$SPACER" "$(N 0105)" part "$(props "Old Spacer")" "$(cfg "3D print" "PLA")" '[]'
cad "$ASM" "$(N 0100)" assembly "$(props "Intake")" '[{"name": "Default", "properties": {"Process": "Hand made"}}]' \
    "$(jq -n --arg d "$DIR" --arg a "$PLATE" --arg b "$ROLLER" --arg c "$BRACKET" --arg s "$SHAFT" --arg o "$SPACER" '[
        {path: "\($d)/\($a)", configuration: "Default", quantity: 2},
        {path: "\($d)/\($b)", configuration: "Default", quantity: 3},
        {path: "\($d)/\($c)", configuration: "Default", quantity: 2},
        {path: "\($d)/\($s)", configuration: "Default", quantity: 3},
        {path: "\($d)/\($o)", configuration: "Default", quantity: 4}]')"
cad "$DRAWING" "$(N 0101)" drawing "$(props "Side Plate")" '[]' "$(jq -n --arg p "$DIR/$PLATE" '[{path: $p}]')"
LIB="$LIBRARY_FOLDER/Electronics/Motors"
LIBPART="$TEAM_NUMBER-$YY-$LIBRARY_SUBSYSTEM-0901 CTRE WCP-0940 Kraken X60.SLDPRT"
(
    DIR="$LIB"
    cad "$LIBPART" "$TEAM_NUMBER-$YY-$LIBRARY_SUBSYSTEM-0901" part         "$(jq -n '{Name: "Kraken X60", Designer: "pdm-test-a", Subsystem: "Library", Vendor: "CTRE", "Vendor PN": "WCP-0940",
            Source: "https://store.ctr-electronics.com/products/kraken-x60"}')" "$(cfg "COTS" "Mixed")" '[]'
)

push() {
    (cd "$work/repo" && git add -A 2>/dev/null && gitea_git "$GITEA_TEST_USER_A" "$apw" commit -qm "$1" &&
        gitea_git "$GITEA_TEST_USER_A" "$apw" push -q -o "pdm-client=$ADDIN_VERSION" "${GITEA_URL}$GITEA_ORG/$TR.git" "HEAD:$VAULT_BRANCH") ||
        pdm_die "Could not push: $1"
}
(cd "$work/repo" && git init -q -b "$VAULT_BRANCH" && git lfs install --local >/dev/null)
(
    cd "$work/repo"
    git add .pdm/materials.json
    gitea_git "$GITEA_ADMIN_USER" "$admin_token" commit -qm "Seed the shared material catalog"
    gitea_git "$GITEA_ADMIN_USER" "$admin_token" push -q -o pdm-maintenance "${GITEA_URL}$GITEA_ORG/$TR.git" "HEAD:$VAULT_BRANCH"
)
push "Start the intake: side plate, roller, bracket, shaft and spacer"

# Second check-in: a new side plate version, and the spacer is no longer used.
chmod u+w -- "$work/repo/$DIR/$PLATE" "$work/repo/$DIR/$SPACER"
head -c 6000 /dev/urandom > "$work/repo/$DIR/$PLATE"
rm "$work/repo/$DIR/$SPACER" "$work/repo/.pdm/meta/$DIR/$SPACER.json"
jq --arg o "$DIR/$SPACER" '.references |= map(select(.path != $o))' "$work/repo/.pdm/meta/$DIR/$ASM.json" > "$work/asm.json"
mv "$work/asm.json" "$work/repo/.pdm/meta/$DIR/$ASM.json"
push "Thicker side plate, drop the old spacer"

pdm_log "Waiting for the portal to index it"
id_of() { papi GET "/files/by-path?repo=$TR&path=$(jq -rn --arg p "$DIR/$1" '$p|@uri')" 2>/dev/null | jq -r '.file.id // empty'; }
for _ in $(seq 1 60); do
    [[ -n "$(id_of "$PLATE")" && -z "$(id_of "$SPACER")" ]] && break
    sleep 1
done
plate="$(id_of "$PLATE")"
[[ -n "$plate" ]] || pdm_die "The portal did not index $TR within 60 s"

pdm_log "Previews and releases"
oid="$(papi GET "/files/$plate" | jq -r .latest.lfsOid)"
papi PUT "/blobs/$oid/preview.glb" --data-binary "@$work/files/preview.glb" -H "Content-Type: model/gltf-binary" >/dev/null
papi PUT "/blobs/$oid/preview.png" --data-binary "@$work/files/preview.png" -H "Content-Type: image/png" >/dev/null

release() {
    local name="$1" comment="$2" id rel
    id="$(id_of "$name")"
    rel="$(papi POST "/files/$id/release" -H "Content-Type: application/json" -H "X-Pdm-Csrf: 1" \
        -d "$(jq -n --arg c "$comment" '{comment: $c}')" | jq -r .id)"
    local base="${name%.*}"
    for ext in pdf dxf step stl; do
        papi PUT "/releases/$rel/done/$(jq -rn --arg n "$base.$ext" '$n|@uri')" --data-binary "@$work/files/part.$ext" >/dev/null
    done
}
release "$PLATE" "Ready to cut on the router"
release "$ROLLER" "Ready for the lathe"
release "$BRACKET" "Print 2 in PETG"

pdm_log "Check outs"
lock() {
    local who="$1" pw="$2" path="$3"
    curl -sS -f -o /dev/null -X POST -K - -H "Content-Type: application/vnd.git-lfs+json" -H "Accept: application/vnd.git-lfs+json" \
        -d "$(jq -n --arg p "$path" '{path: $p}')" "${GITEA_URL}$GITEA_ORG/$TR.git/info/lfs/locks" \
        <<< "user = \"$who:$pw\"" || pdm_die "Could not check out $path as $who"
}
lock "$GITEA_TEST_USER_A" "$apw" "$DIR/$SHAFT"
lock "$PORTAL_E2E_USER" "$epw" "$DIR/$ASM"
papi POST "/locks/refresh?repo=$TR" -H "X-Pdm-Csrf: 1" >/dev/null

pdm_log "Done. Sample data is in $GITEA_ORG/$TR (Admin, Storage and test data, Show data from)."

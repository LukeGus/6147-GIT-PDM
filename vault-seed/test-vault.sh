#!/usr/bin/env bash
# Round trip test of the vault seed against the server. Run from your PC: bash vault-seed/test-vault.sh
# 1. Remakes the test repo SEED_TEST_REPO with the PDM hook and pushes the seed there with push-seed.sh.
# 2. Checks push-seed.sh never overwrites: run again, change a file on the server, delete another, run again.
# 3. Adds Bracket.SLDPRT and "bracket copy.sldprt", clones fresh twice (plain git clone, and the add-in's setup
#    steps from DESIGN.md with no global Git config) and checks both files are LFS, lockable and read-only.
# 4. Checks the real vault (read only): seed files are there and the CAD rules still hold.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG VAULT_REPO VAULT_BRANCH SEED_TEST_REPO GITEA_ADMIN_USER GITEA_BOT_USER \
    GITEA_TEST_USER_A ARCHIVE_DIR SEASON

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
check() { local label="$1"; shift; if "$@" >/dev/null 2>&1; then ok "$label"; else fail "$label"; fi; }
work="$(mktemp -d)"
trap 'gitea_auth_clear; rm -rf "$work"' EXIT

ADMIN="$GITEA_ADMIN_USER"
A="$GITEA_TEST_USER_A"
ADMIN_TOKEN="$(pdm_secret GITEA_ADMIN_TOKEN)"
A_PASS="$(pdm_secret GITEA_TEST_A_PASSWORD)"
remote="${GITEA_URL}$GITEA_ORG/$SEED_TEST_REPO.git"
as_admin() { gitea_git "$ADMIN" "$ADMIN_TOKEN" -c core.safecrlf=false "$@"; }
as_a() { gitea_git "$A" "$A_PASS" -c core.safecrlf=false "$@"; }
LOWER="bracket copy.sldprt"
UPPER="Bracket.SLDPRT"
SUB="$SEASON/Robot/DT Drivetrain"

# Read-only as Windows sees it (the R attribute). Falls back to the write bit elsewhere.
is_readonly() {
    if command -v cygpath >/dev/null 2>&1; then
        [[ "$(powershell -NoProfile -Command "(Get-Item -LiteralPath '$(cygpath -w "$1")').IsReadOnly" | tr -d '\r')" == True ]]
    else
        [[ ! -w "$1" ]]
    fi
}

echo "== Test repo $GITEA_ORG/$SEED_TEST_REPO"
gitea_auth_token "$ADMIN_TOKEN"
gitea_api DELETE "/repos/$GITEA_ORG/$SEED_TEST_REPO"
[[ "$API_CODE" == 204 || "$API_CODE" == 404 ]] || pdm_die "Could not delete the old test repo ($API_CODE)"
gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$SEED_TEST_REPO" --arg b "$VAULT_BRANCH" \
    '{name: $r, description: "Vault seed test, made by vault-seed/test-vault.sh", private: true, auto_init: false, default_branch: $b}')"
gitea_api_ok PUT "/repos/$GITEA_ORG/$SEED_TEST_REPO/collaborators/$A" '{"permission": "write"}'
gitea_api_ok PUT "/repos/$GITEA_ORG/$SEED_TEST_REPO/collaborators/$GITEA_BOT_USER" '{"permission": "read"}'
bash "$PDM_ROOT/server/hooks/install-hook.sh" "$SEED_TEST_REPO" >/dev/null || pdm_die "Could not install the hook"
ok "test repo made, with the PDM hook"

echo "== push-seed.sh"
out="$(bash "$here/push-seed.sh" "$SEED_TEST_REPO" 2>&1)"
if grep -q '^Pushed ' <<< "$out"; then ok "first run pushes the seed ($(grep -c "^Adding: " <<< "$out") files)"; else fail "first run: $out"; fi
out="$(bash "$here/push-seed.sh" "$SEED_TEST_REPO" 2>&1)"
check "second run adds nothing" grep -q '^Nothing to add' <<< "$out"

cd "$work" || exit 1
as_admin clone -q "$remote" edit 2>/dev/null
echo "Changed on the server by an admin." > edit/README.txt
as_admin -C edit rm -q -- "$SEASON/Offseason/README.txt"
as_admin -C edit commit -qam "Change README, remove Offseason"
as_admin -C edit push -q origin "HEAD:$VAULT_BRANCH" 2>/dev/null || fail "could not push the edit"
out="$(bash "$here/push-seed.sh" "$SEED_TEST_REPO" 2>&1)"
check "third run keeps the changed README.txt" grep -qx 'Kept as is (different from the seed): README.txt' <<< "$out"
check "third run adds back only $SEASON/Offseason/README.txt" test "$(grep '^Adding: ' <<< "$out")" = "Adding: $SEASON/Offseason/README.txt"
as_admin -C edit pull -q --rebase origin "$VAULT_BRANCH" 2>/dev/null
check "the server still has the admin's README.txt" grep -qx 'Changed on the server by an admin.' edit/README.txt
if bash "$here/push-seed.sh" "$SEED_TEST_REPO" --replace "nope.txt" >/dev/null 2>&1; then fail "--replace took a path that is not a seed file"; else ok "--replace refuses a path that is not a seed file"; fi
out="$(bash "$here/push-seed.sh" "$SEED_TEST_REPO" --replace README.txt 2>&1)"
check "--replace README.txt puts the seed text back" grep -qx 'Replacing: README.txt' <<< "$out"
as_admin -C edit pull -q --rebase origin "$VAULT_BRANCH" 2>/dev/null
check "the server has the seed README.txt again" test "$(tr -d '\r' < edit/README.txt)" = "$(tr -d '\r' < "$here/content/README.txt")"

echo "== remove-folders.sh"
mkdir -p edit/Extra/Inner
echo "Extra folder." > edit/Extra/README.txt
echo "Inner folder." > edit/Extra/Inner/README.txt
head -c 1000 /dev/urandom > edit/Extra/Inner/Plate.SLDPRT
as_admin -C edit add -A && as_admin -C edit commit -qm "Add Extra"
as_admin -C edit push -q origin "HEAD:$VAULT_BRANCH" 2>/dev/null || fail "could not push Extra"
if bash "$here/remove-folders.sh" --repo "$SEED_TEST_REPO" Extra >/dev/null 2>&1; then fail "removed a folder with a CAD file in it"; else ok "refuses to remove a folder with a CAD file in it"; fi
as_admin -C edit rm -q -- Extra/Inner/Plate.SLDPRT && as_admin -C edit commit -qm "Remove Plate"
as_admin -C edit push -q origin "HEAD:$VAULT_BRANCH" 2>/dev/null || fail "could not push the Plate removal"
out="$(bash "$here/remove-folders.sh" --repo "$SEED_TEST_REPO" Extra 2>&1)"
check "removes a folder that only has README.txt files" grep -q '^Pushed ' <<< "$out"
out="$(bash "$here/remove-folders.sh" --repo "$SEED_TEST_REPO" Extra 2>&1)"
check "second run has nothing to remove" grep -q '^Nothing to remove' <<< "$out"

echo "== CAD files in both letter cases"
as_a clone -q "$remote" a 2>/dev/null
head -c 200000 /dev/urandom > "a/$SUB/$UPPER"
cp "a/$SUB/$UPPER" "a/$SUB/$LOWER"
sum="$(sha256sum "a/$SUB/$UPPER" | cut -d' ' -f1)"
mkdir -p "a/.pdm/meta/$SUB"
jq -n --arg p "$SUB/$UPPER" '{schemaVersion: 1, path: $p, number: null, kind: "part", swVersion: 2026,
    properties: {}, configurations: [], references: []}' > "a/.pdm/meta/$SUB/$UPPER.json"
as_a -C a add -A
as_a -C a commit -qm "Add two test parts"
as_a -C a push -q origin "HEAD:$VAULT_BRANCH" 2>/dev/null || fail "push of the test parts failed"

# Clone 1: plain git clone with this PC's normal Git setup.
as_a clone -q "$remote" c1 2>/dev/null
# Clone 2: the add-in's setup steps (DESIGN.md section 11), with no global or system Git config.
: > "$work/empty.gitconfig"
fresh() { GIT_CONFIG_GLOBAL="$work/empty.gitconfig" GIT_CONFIG_NOSYSTEM=1 as_a "$@"; }
GIT_LFS_SKIP_SMUDGE=1 fresh clone -q "$remote" c2 2>/dev/null
fresh -C c2 lfs install --local >/dev/null
fresh -C c2 config "lfs.${remote}/info/lfs.locksverify" true
# git-lfs only makes files read-only that changed between two commits, so a new clone needs this once.
fresh -C c2 lfs post-checkout "$(printf '0%.0s' {1..40})" HEAD 1
fresh -C c2 lfs pull 2>/dev/null

for c in c1 c2; do
    label="clone $c ($([[ $c == c1 ]] && echo "plain git clone" || echo "add-in setup steps"))"
    lfs_files="$(as_a -C "$c" lfs ls-files -n 2>/dev/null)"
    for f in "$UPPER" "$LOWER"; do
        p="$c/$SUB/$f"
        check "$label: $f is stored in LFS" grep -qxF "$SUB/$f" <<< "$lfs_files"
        check "$label: $f is lockable" bash -c "git -C $(pdm_quote "$c") check-attr lockable -- $(pdm_quote "$SUB/$f") | grep -q 'lockable: set'"
        check "$label: $f has the real content" test "$(sha256sum "$p" | cut -d' ' -f1)" = "$sum"
        if is_readonly "$p"; then ok "$label: $f is read-only after checkout"; else fail "$label: $f is NOT read-only after checkout"; fi
    done
    m="$c/.pdm/meta/$SUB/$UPPER.json"
    check "$label: meta file is plain text JSON" jq -e '.kind == "part"' "$m"
    if is_readonly "$m"; then fail "$label: meta file is read-only"; else ok "$label: meta file is writable"; fi
done

# Check out and check in the lower case copy with the add-in's clone.
lock_out="$(fresh -C c2 lfs lock "$SUB/$LOWER" 2>&1)"
if [[ $? -eq 0 ]]; then ok "lock $LOWER: $(tr -d '\r' <<< "$lock_out")"; else fail "lock $LOWER: $lock_out"; fi
if is_readonly "c2/$SUB/$LOWER"; then fail "$LOWER is still read-only after check out"; else ok "$LOWER is writable after check out"; fi
locks="$(fresh -C c2 lfs locks --json 2>/dev/null)"
check "the server lists the lock for $A" jq -e --arg p "$SUB/$LOWER" --arg u "$A" 'any(.[]; .path == $p and .owner.name == $u)' <<< "$locks"
head -c 1000 /dev/urandom >> "c2/$SUB/$LOWER"
fresh -C c2 commit -qam "Change the lower case copy"
if fresh -C c2 push -q origin "HEAD:$VAULT_BRANCH" 2>/dev/null; then ok "check in of the checked out $LOWER is accepted"; else fail "check in of $LOWER was refused"; fi
fresh -C c2 lfs unlock "$SUB/$LOWER" >/dev/null 2>&1 || fail "unlock $LOWER"
if is_readonly "c2/$SUB/$LOWER"; then ok "$LOWER is read-only again after unlock"; else fail "$LOWER is writable after unlock"; fi

echo "== The vault $GITEA_ORG/$VAULT_REPO (read only)"
bash "$here/render.sh" "$work/seed" || pdm_die "Could not render the seed"
if GIT_LFS_SKIP_SMUDGE=1 as_admin clone -q "${GITEA_URL}$GITEA_ORG/$VAULT_REPO.git" vault 2>/dev/null &&
    as_admin -C vault rev-parse -q --verify HEAD >/dev/null; then
    declare -A have=()
    while IFS= read -r -d '' p; do have["${p,,}"]=1; done < <(as_admin -C vault ls-files -z)
    missing=""
    while IFS= read -r -d '' f; do
        rel="${f#"$work/seed"/}"
        [[ -n "${have[${rel,,}]:-}" ]] || missing+=" '$rel'"
    done < <(find "$work/seed" -type f -print0)
    if [[ -z "$missing" ]]; then ok "the vault has every seed file"; else fail "the vault is missing:$missing"; fi
    old="$(as_admin -C vault ls-files | grep -E "^(00 Templates|01 Library|02 Field and KoP|$SEASON Robot|Prototypes|Offseason|Library/COTS|$SEASON/KoP)/" | head -3)"
    if [[ -z "$old" ]]; then ok "no folders from the old layout are left"; else fail "old layout files left: $old"; fi
    bad=""
    for e in sldprt SLDPRT sldasm SLDASM slddrw SLDDRW step STEP stl pdf; do
        got="$(git -C vault -c core.ignorecase=false check-attr filter lockable -- "x/Part.$e" | awk -F': ' '{printf "%s ", $3}')"
        [[ "$got" == "lfs set " ]] || bad+=" .$e"
    done
    if [[ -z "$bad" ]]; then ok "the vault's .gitattributes makes CAD files LFS and lockable in both cases"; else fail "not LFS and lockable in the vault:$bad"; fi
    check "the vault's settings.json is valid JSON for season $SEASON" jq -e --argjson s "$SEASON" '.season == $s' vault/.pdm/settings.json
else
    fail "the vault is empty or could not be cloned (run: bash vault-seed/push-seed.sh)"
fi

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"

#!/usr/bin/env bash
# Lock test with two test users and two clones on this PC. Run from your PC:
#   bash server/hooks/test-locks.sh --hook       with the PDM hook (prints OK or FAIL per check)
#   bash server/hooks/test-locks.sh --no-hook    without it, to see what Gitea does on its own (prints what happened)
# Deletes and makes the test repo (LOCK_TEST_REPO) again each run. Never touches the vault.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_with_test_accounts "$@"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG LOCK_TEST_REPO GITEA_ADMIN_USER GITEA_BOT_USER GITEA_TEST_USER_A GITEA_TEST_USER_B \
    ARCHIVE_DIR VAULT_BRANCH

MODE="${1:---hook}"
[[ "$MODE" == --hook || "$MODE" == --no-hook ]] || pdm_die "Usage: test-locks.sh --hook | --no-hook"
KEEP="${PDM_KEEP_CLONES:-0}"

work="$(mktemp -d)"
cleanup() { gitea_auth_clear; ((KEEP)) || rm -rf "$work"; }
trap cleanup EXIT
remote="${GITEA_URL}$GITEA_ORG/$LOCK_TEST_REPO.git"
lfs_url="$remote/info/lfs"
A="$GITEA_TEST_USER_A"
B="$GITEA_TEST_USER_B"
ADMIN="$GITEA_ADMIN_USER"
declare -A PASS=([$A]="$(pdm_secret GITEA_TEST_A_PASSWORD)" [$B]="$(pdm_secret GITEA_TEST_B_PASSWORD)"
    [$ADMIN]="$(pdm_secret GITEA_ADMIN_TOKEN)")

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }

# Runs git as one of the users.
as() { local who="$1"; shift; gitea_git "$who" "${PASS[$who]}" "$@"; }

# Remake the test repo.
gitea_auth_token "${PASS[$ADMIN]}"
gitea_api DELETE "/repos/$GITEA_ORG/$LOCK_TEST_REPO"
[[ "$API_CODE" == 204 || "$API_CODE" == 404 ]] || pdm_die "Could not delete the old test repo ($API_CODE)"
gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$LOCK_TEST_REPO" --arg b "$VAULT_BRANCH" \
    '{name: $r, description: "Lock test, made by server/hooks/test-locks.sh", private: true, auto_init: false, default_branch: $b}')"
for u in "$A" "$B"; do gitea_api_ok PUT "/repos/$GITEA_ORG/$LOCK_TEST_REPO/collaborators/$u" '{"permission": "write"}'; done
gitea_api_ok PUT "/repos/$GITEA_ORG/$LOCK_TEST_REPO/collaborators/$GITEA_BOT_USER" '{"permission": "read"}'
if [[ "$MODE" == --hook ]]; then
    bash "$here/install-hook.sh" "$LOCK_TEST_REPO" >/dev/null || pdm_die "Could not install the hook"
fi
echo "Test repo: ${GITEA_URL}$GITEA_ORG/$LOCK_TEST_REPO ($MODE)"

# Seed as admin, including a file in Archive (needs the pdm-archive option when the hook is on).
cd "$work" || exit 1
as "$A" clone -q "$remote" a 2>/dev/null
as "$A" -C a lfs install --local >/dev/null
cat > a/.gitattributes <<'EOF'
*.SLDPRT filter=lfs diff=lfs merge=lfs -text lockable
*.bin filter=lfs diff=lfs merge=lfs -text
EOF
mkdir -p "a/$ARCHIVE_DIR"
head -c 65536 /dev/urandom > a/Bracket.SLDPRT
head -c 65536 /dev/urandom > a/Free.SLDPRT
echo "Last season" > "a/$ARCHIVE_DIR/old.txt"
as "$A" -C a add -A
as "$A" -C a commit -qm "Seed lock test"
seed_out="$(as "$ADMIN" -C a push -o pdm-archive origin "HEAD:$VAULT_BRANCH" 2>&1)" ||
    pdm_die "Seed push failed: $seed_out"
as "$A" -C a fetch -q origin
as "$A" -C a branch -q --set-upstream-to "origin/$VAULT_BRANCH" 2>/dev/null

lock_out="$(as "$A" -C a lfs lock Bracket.SLDPRT 2>&1)" || pdm_die "Lock failed: $lock_out"
echo "$A checked out Bracket.SLDPRT: $lock_out"

as "$B" clone -q "$remote" b 2>/dev/null
as "$B" -C b lfs install --local >/dev/null

reset_b() { as "$B" -C b fetch -q origin && as "$B" -C b reset -q --hard "origin/$VAULT_BRANCH"; }
edit() { chmod u+w "$1" 2>/dev/null; head -c 1024 /dev/urandom >> "$1"; }

# Pushes and prints ACCEPTED, REJECTED BY SERVER or STOPPED ON PC, plus the message lines.
RESULT=""
try_push() {
    local who="$1" dir="$2" label="$3"
    shift 3
    local out rc
    out="$(as "$who" -C "$dir" push "$@" origin "HEAD:$VAULT_BRANCH" 2>&1)"
    rc=$?
    if ((rc == 0)); then
        RESULT=ACCEPTED
    elif grep -q "pre-receive hook declined\|remote rejected" <<< "$out"; then
        RESULT="REJECTED BY SERVER"
    else
        RESULT="STOPPED ON PC"
    fi
    printf '\n%s\n  -> %s\n' "$label" "$RESULT"
    grep -E "^remote: .+|[Ll]ock|Unable to push" <<< "$out" | grep -v "^remote: *$" | sed 's/^/     | /' | head -12
}

expect() {
    local want="$1" label="$2"
    if [[ "$MODE" == --no-hook ]]; then return; fi
    if [[ "$RESULT" =~ ^($want)$ ]]; then ok "$label: $RESULT"; else fail "$label: $RESULT (expected $want)"; fi
}

# 1. Normal push of a locked file. git-lfs on the PC checks locks first.
reset_b; edit b/Bracket.SLDPRT; as "$B" -C b commit -qam "B edits Bracket"
try_push "$B" b "1. $B changes Bracket.SLDPRT (checked out by $A), normal push"
expect "STOPPED ON PC|REJECTED BY SERVER" "locked file, normal push"

# 2. Same, with the git-lfs lock check on the PC turned off. Only the server can stop this.
# From here on B keeps that check off, so every result below is the server's.
as "$B" -C b config "lfs.$lfs_url.locksverify" false
reset_b; edit b/Bracket.SLDPRT; as "$B" -C b commit -qam "B edits Bracket again"
try_push "$B" b "2. $B changes Bracket.SLDPRT with the PC lock check off (lfs.locksverify=false)"
RESULT2="$RESULT"
expect "REJECTED BY SERVER" "locked file, PC lock check off"

# 3. Same, with plain Git (no LFS pre-push hook at all).
reset_b; edit b/Bracket.SLDPRT; as "$B" -C b commit -qam "B edits Bracket with plain git"
try_push "$B" b "3. $B changes Bracket.SLDPRT with plain Git (git push --no-verify)" --no-verify
expect "REJECTED BY SERVER" "locked file, plain git"

# 4. Rename the locked file.
reset_b; as "$B" -C b mv Bracket.SLDPRT Bracket2.SLDPRT; as "$B" -C b commit -qm "B renames Bracket"
try_push "$B" b "4. $B renames Bracket.SLDPRT (checked out by $A)"
expect "REJECTED BY SERVER" "rename of a locked file"

# 5. and 6. Archive
reset_b; echo "changed" >> "b/$ARCHIVE_DIR/old.txt"; as "$B" -C b commit -qam "B edits Archive"
try_push "$B" b "5. $B changes $ARCHIVE_DIR/old.txt"
expect "REJECTED BY SERVER" "change in Archive"

reset_b; echo "new" > "b/$ARCHIVE_DIR/new.txt"; as "$B" -C b add -A; as "$B" -C b commit -qm "B adds to Archive"
try_push "$B" b "6. $B adds $ARCHIVE_DIR/new.txt"
expect "REJECTED BY SERVER" "new file in Archive"

reset_b; echo "admin" >> "b/$ARCHIVE_DIR/old.txt"; as "$B" -C b commit -qam "Admin edits Archive"
try_push "$ADMIN" b "7. $ADMIN changes $ARCHIVE_DIR/old.txt without the pdm-archive option"
expect "REJECTED BY SERVER" "admin change in Archive without option"

# Things that must still work.
reset_b; edit b/Free.SLDPRT; as "$B" -C b commit -qam "B edits Free"
try_push "$B" b "8. $B changes Free.SLDPRT (nobody has it checked out)"
expect ACCEPTED "unlocked file"

as "$A" -C a pull -q --rebase origin "$VAULT_BRANCH" 2>/dev/null
edit a/Bracket.SLDPRT; as "$A" -C a commit -qam "A edits Bracket"
try_push "$A" a "9. $A changes Bracket.SLDPRT (A has it checked out)"
expect ACCEPTED "own locked file"

reset_b; echo "admin ok" >> "b/$ARCHIVE_DIR/old.txt"; as "$B" -C b commit -qam "Admin edits Archive with option"
try_push "$ADMIN" b "10. $ADMIN changes $ARCHIVE_DIR/old.txt with -o pdm-archive" -o pdm-archive
expect ACCEPTED "admin change in Archive with option"

unlock_out="$(as "$A" -C a lfs unlock Bracket.SLDPRT 2>&1)" || fail "unlock: $unlock_out"
echo
echo "$A checked Bracket.SLDPRT back in (unlocked)."

echo
if [[ "$MODE" == --no-hook ]]; then
    if [[ "$RESULT2" == ACCEPTED ]]; then
        echo "Answer: Gitea on its own does NOT stop a push that changes a file someone else has checked out."
    else
        echo "Answer: Gitea on its own stopped the push in test 2 ($RESULT2)."
    fi
    exit 0
fi
if ((fails == 0)); then echo "All lock checks passed"; else echo "$fails lock check(s) failed"; fi
exit "$fails"

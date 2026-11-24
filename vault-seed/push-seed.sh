#!/usr/bin/env bash
# Pushes the vault seed (vault-seed/content) to the vault repo. Never overwrites or deletes a file
# that is already there: it only adds missing ones, and lists files that differ from the seed.
# Run from your PC:  bash vault-seed/push-seed.sh [repo]   (default VAULT_REPO)
# To update seed files on purpose:  bash vault-seed/push-seed.sh [repo] --replace "README.txt" ".gitattributes"
# --replace only touches the paths you name, and only if they are seed files.
# Safe to run again. Pushes as the admin account, with -o pdm-archive when it adds files in Archive.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITEA_URL GITEA_ORG VAULT_REPO VAULT_BRANCH GITEA_ADMIN_USER ARCHIVE_DIR

REPO="$VAULT_REPO"
declare -A replace=()
if [[ $# -gt 0 && "$1" != --replace ]]; then REPO="$1"; shift; fi
if [[ $# -gt 0 ]]; then
    [[ "$1" == --replace && $# -gt 1 ]] || pdm_die "Usage: push-seed.sh [repo] [--replace PATH...]"
    shift
    for p in "$@"; do replace["${p,,}"]=1; done
fi
ADMIN="$GITEA_ADMIN_USER"
TOKEN="$(pdm_secret GITEA_ADMIN_TOKEN)"
remote="${GITEA_URL}$GITEA_ORG/$REPO.git"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
g() { gitea_git "$ADMIN" "$TOKEN" -C "$work/vault" -c core.safecrlf=false "$@"; }

bash "$here/render.sh" "$work/seed" || pdm_die "Could not render the seed"

# Compare published LFS pointers without downloading every CAD file.
GIT_LFS_SKIP_SMUDGE=1 gitea_git "$ADMIN" "$TOKEN" clone -q "$remote" "$work/vault" 2>"$work/clone.err" ||
    pdm_die "Could not clone $remote: $(tr -d '\r' < "$work/clone.err" | head -3)"
empty=0
if ! g rev-parse -q --verify HEAD >/dev/null; then
    empty=1
    g checkout -q -b "$VAULT_BRANCH" || pdm_die "Could not start branch $VAULT_BRANCH"
fi
g lfs install --local >/dev/null || pdm_die "Could not enable Git LFS in the seed clone"

# Lower case list of tracked paths, because Windows treats Bracket.SLDPRT and bracket.sldprt as the same file.
declare -A have=()
if ((empty == 0)); then
    while IFS= read -r -d '' p; do have["${p,,}"]="$p"; done < <(g ls-files -z)
fi

added=() replaced=() differ=() same=0 archive=0
while IFS= read -r -d '' f; do
    rel="${f#"$work/seed"/}"
    existing="${have[${rel,,}]:-}"
    if [[ -n "$existing" ]]; then
        if g cat-file blob "HEAD:$existing" | cmp -s - "$f" ||
            { [[ "$(g check-attr filter -- "$existing")" == *": filter: lfs" ]] &&
              g cat-file blob "HEAD:$existing" | cmp -s - <(g lfs pointer --file="$f" 2>/dev/null); }; then
            same=$((same + 1))
        elif [[ -n "${replace[${rel,,}]:-}" ]]; then
            chmod u+w -- "$work/vault/$existing" || pdm_die "Could not make $existing writable in the seed clone"
            cp -- "$f" "$work/vault/$existing" || pdm_die "Could not replace $existing"
            replaced+=("$existing")
        else
            differ+=("$existing")
        fi
        unset "replace[${rel,,}]"
        continue
    fi
    if [[ -e "$work/vault/$rel" ]]; then
        differ+=("$rel (untracked)")
        continue
    fi
    mkdir -p "$(dirname "$work/vault/$rel")"
    cp -- "$f" "$work/vault/$rel" || pdm_die "Could not add $rel"
    added+=("$rel")
    unset "replace[${rel,,}]"
    [[ "${rel,,}" == "${ARCHIVE_DIR,,}/"* ]] && archive=1
done < <(find "$work/seed" -type f -print0 | sort -z)

((${#replace[@]} == 0)) || pdm_die "Not seed files, nothing was changed: ${!replace[*]}"
echo "Vault: $remote"
echo "Already there and the same as the seed: $same file(s)"
for p in "${differ[@]}"; do echo "Kept as is (different from the seed): $p"; done
if ((${#added[@]} + ${#replaced[@]} == 0)); then
    echo "Nothing to add. The vault has every seed file."
    exit 0
fi
for p in "${added[@]}"; do echo "Adding: $p"; done
for p in "${replaced[@]}"; do echo "Replacing: $p"; done

g add -- "${added[@]}" "${replaced[@]}" || pdm_die "git add failed"
if ((empty)); then
    msg="Start the vault: folders, settings and file rules"
elif ((${#replaced[@]})); then
    msg="Update vault seed files"
else
    msg="Add missing vault seed files"
fi
g commit -q -m "$msg" || pdm_die "git commit failed"
opts=(-o pdm-maintenance)
((archive)) && opts+=(-o pdm-archive)
out="$(g push "${opts[@]}" origin "HEAD:$VAULT_BRANCH" 2>&1)" || pdm_die "Push failed: $(tr -d '\r' <<< "$out" | grep -v '^remote: *$' | tail -8)"
echo "Pushed $(g rev-parse --short HEAD) with ${#added[@]} new and ${#replaced[@]} replaced file(s)."

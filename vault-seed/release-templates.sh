#!/usr/bin/env bash
# Publishes the template tag after the seed is checked in and verifies the LFS object IDs.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../scripts/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require ADDIN_TEMPLATES_DIR ADDIN_TEMPLATES_RELEASE GITEA_ADMIN_USER GITEA_ORG GITEA_URL VAULT_REPO VAULT_BRANCH
repo="${1:-$VAULT_REPO}"
token="$(pdm_secret GITEA_ADMIN_TOKEN)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
g() { gitea_git "$GITEA_ADMIN_USER" "$token" -C "$work/vault" "$@"; }
GIT_LFS_SKIP_SMUDGE=1 gitea_git "$GITEA_ADMIN_USER" "$token" clone -q --branch "$VAULT_BRANCH" \
    "$GITEA_URL$GITEA_ORG/$repo.git" "$work/vault"
tag="$ADDIN_TEMPLATES_RELEASE"
target=HEAD
if g rev-parse --verify --quiet "refs/tags/$tag" >/dev/null; then
    target="refs/tags/$tag"
    [[ "$(g cat-file -t "$target")" == tag ]] || pdm_die "The template release is not an annotated tag"
fi
for file in "6147 Part.prtdot" "6147 Assembly.asmdot" "6147 Drawing.drwdot" \
    "6147 ANSI A.slddrt" "6147 BOM.sldbomtbt" "6147 Materials.sldmat"; do
    source_file="$here/templates/$file"
    path="$ADDIN_TEMPLATES_DIR/$file"
    [[ -s "$source_file" ]] || pdm_die "Missing template: $file"
    expected="$(g lfs pointer --file="$source_file" 2>/dev/null)"
    [[ "$(g show "$target:$path")" == "$expected" ]] || pdm_die "Template differs from seed: $file"
    [[ "$(g show "HEAD:$path")" == "$expected" ]] || pdm_die "The vault branch has a different template: $file"
done
if [[ "$target" == HEAD ]]; then
    g tag -a "$tag" -m "Approved 6147 SOLIDWORKS template set"
    g push origin "refs/tags/$tag:refs/tags/$tag"
fi
g config --local lfs.fetchinclude Library
g lfs pull --include="$ADDIN_TEMPLATES_DIR/**" --exclude=""
for file in "$here/templates"/6147*; do
    cmp "$file" "$work/vault/$ADDIN_TEMPLATES_DIR/$(basename "$file")"
done
echo "Verified template release $tag and all six LFS files."

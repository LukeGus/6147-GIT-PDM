#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/lib.sh"
source "$here/gitea-api.sh"
pdm_load_config
pdm_require G12_TEST_REPO G12_LIBRARY_VENDOR_NUMBERS VAULT_REPO VAULT_BRANCH GITEA_ORG GITEA_ADMIN_USER \
    GITEA_BOT_USER PORTAL_TEST_REPO ADDIN_TEST_REPO LOCK_TEST_REPO SEED_TEST_REPO CT_ADMIN_USER PORTAL_DB_NAME \
    PORTAL_DATA_DIR PORTAL_INTERNAL_PORT ADDIN_TEMPLATES_DIR ADDIN_TEMPLATES_RELEASE LIBRARY_FOLDER
repo="$G12_TEST_REPO"
[[ "$repo" =~ ^pdm-[a-z0-9-]+-test$ ]] || pdm_die "Use a dedicated G12 test repo name."
for other in "$VAULT_REPO" "$PORTAL_TEST_REPO" "$ADDIN_TEST_REPO" "$LOCK_TEST_REPO" "$SEED_TEST_REPO"; do
    [[ "$repo" != "$other" ]] || pdm_die "G12 needs its own repository."
done
action="${1:-}"
[[ "$action" == setup || "$action" == cleanup ]] || pdm_die "Usage: g12-repo.sh setup|cleanup"
api="/repos/$GITEA_ORG/$repo"
label="Disposable G12 rehearsal, managed by scripts/g12-repo.sh"
admin="$(pdm_secret GITEA_ADMIN_TOKEN)"
work="$(mktemp -d)"
trap 'gitea_auth_clear; rm -rf -- "$work"' EXIT
gitea_auth_token "$admin"
gitea_api GET "$api"
if [[ "$API_CODE" == 200 ]]; then
    jq -e --arg label "$label" '.private and .description == $label' <<< "$API_BODY" >/dev/null ||
        pdm_die "The repository already exists with a different purpose."
elif [[ "$API_CODE" != 404 ]]; then
    pdm_die "Could not check the G12 repo ($API_CODE)."
fi

if [[ "$action" == cleanup ]]; then
    if [[ "$API_CODE" == 200 ]]; then gitea_api_ok DELETE "$api"; fi
    psql="sudo -u postgres psql -qAt -v ON_ERROR_STOP=1 -v repo=$(pdm_quote "$repo") -d $(pdm_quote "$PORTAL_DB_NAME")"
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$psql" > "$work/artifacts" <<'SQL'
SELECT DISTINCT substring(r.lfs_oid, 1, 2) || '/' || r.lfs_oid || '/shop/' || s.name
FROM releases r JOIN shop_files s ON s.release_id = r.id
WHERE r.repo = :'repo' AND NOT EXISTS (
    SELECT 1 FROM releases other JOIN shop_files os ON os.release_id = other.id
    WHERE other.repo <> :'repo' AND other.lfs_oid = r.lfs_oid AND os.name = s.name
);
SELECT substring(b.oid, 1, 2) || '/' || b.oid || '/' || b.name FROM blobs b WHERE EXISTS (
    SELECT 1 FROM file_versions v WHERE v.repo = :'repo' AND v.lfs_oid = b.oid
) AND NOT EXISTS (
    SELECT 1 FROM file_versions v WHERE v.repo <> :'repo' AND v.lfs_oid = b.oid
);
SQL
    while IFS= read -r file; do
        [[ "$file" =~ ^[a-f0-9]{2}/[a-f0-9]{64}/(preview\.(png|glb)|shop/[a-zA-Z0-9][a-zA-Z0-9._\ -]*)$ ]] ||
            pdm_die "Unexpected test artifact name."
        printf '%s\n' "$PORTAL_DATA_DIR/files/$file"
    done < "$work/artifacts" > "$work/paths"
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct 'set -e; while IFS= read -r file; do sudo rm -f -- "$file"; done' < "$work/paths"
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$psql" <<'SQL'
BEGIN;
DELETE FROM blobs b WHERE EXISTS (
    SELECT 1 FROM file_versions v WHERE v.repo = :'repo' AND v.lfs_oid = b.oid
) AND NOT EXISTS (
    SELECT 1 FROM file_versions v WHERE v.repo <> :'repo' AND v.lfs_oid = b.oid
);
UPDATE number_reservations n SET used_at = now()
WHERE n.used_at IS NULL AND n.released_at IS NULL AND EXISTS (
    SELECT 1 FROM files f WHERE f.repo = :'repo' AND f.number = n.number
) AND n.reserved_at >= (SELECT min(indexed_at) FROM commits WHERE repo = :'repo');
DELETE FROM releases WHERE repo = :'repo';
DELETE FROM file_references WHERE version_id IN (SELECT id FROM file_versions WHERE repo = :'repo');
UPDATE files SET latest_version_id = NULL WHERE repo = :'repo';
DELETE FROM file_versions WHERE repo = :'repo';
DELETE FROM files WHERE repo = :'repo';
DELETE FROM commits WHERE repo = :'repo';
DELETE FROM repo_settings WHERE repo = :'repo';
DELETE FROM locks WHERE repo = :'repo';
DELETE FROM activity WHERE repo = :'repo';
DELETE FROM purged_deletions WHERE repo = :'repo';
DELETE FROM index_state WHERE repo = :'repo';
COMMIT;
SQL
    PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "sudo rm -rf -- $(pdm_quote "$PORTAL_DATA_DIR/repos/$repo.git")"
    pdm_log "Removed the G12 repo and portal records."
    exit 0
fi

if [[ "$API_CODE" == 404 ]]; then
    gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$repo" --arg b "$VAULT_BRANCH" --arg d "$label" \
        '{name: $r, description: $d, private: true, auto_init: false, default_branch: $b}')"
fi
gitea_api_ok PUT "$api/collaborators/$GITEA_BOT_USER" '{"permission":"read"}'
source_url="${GITEA_URL}$GITEA_ORG/$VAULT_REPO.git"
test_url="${GITEA_URL}$GITEA_ORG/$repo.git"
add_subsystem_folders() {
    local tree="$1" folder
    while IFS= read -r folder; do
        mkdir -p "$tree/$folder"
        if [[ ! -f "$tree/$folder/README.txt" ]]; then
            printf 'CAD files for this subsystem go here.\n' > "$tree/$folder/README.txt"
        fi
    done < <(jq -er '.subsystems[].folder' "$tree/.pdm/settings.json" | tr -d '\r')
}
gitea_api GET "$api/branches/$VAULT_BRANCH"
if [[ "$API_CODE" == 404 ]]; then
    GIT_LFS_SKIP_SMUDGE=1 gitea_git "$GITEA_ADMIN_USER" "$admin" clone -q --depth 1 --branch "$VAULT_BRANCH" "$source_url" "$work/source"
    IFS=, read -ra vendors <<< "$G12_LIBRARY_VENDOR_NUMBERS"
    [[ ${#vendors[@]} == 2 && "${vendors[0]}" != "${vendors[1]}" ]] || pdm_die "Choose two distinct library parts."
    snapshot=(.gitattributes .gitignore .pdm/settings.json .pdm/schema "$ADDIN_TEMPLATES_DIR")
    lfs=("$ADDIN_TEMPLATES_DIR/**")
    for vendor in "${vendors[@]}"; do
        mapfile -t parts < <(find "$work/source/.pdm/meta/$LIBRARY_FOLDER" -type f -name '*.json' -exec \
            jq -r --arg v "$vendor" 'select(.properties["Vendor PN"] == $v and .kind == "part") | .path' {} + | tr -d '\r')
        [[ ${#parts[@]} == 1 && "${parts[0]}" == "$LIBRARY_FOLDER/"* ]] || pdm_die "Expected one library part for $vendor."
        snapshot+=("${parts[0]}" ".pdm/meta/${parts[0]}.json")
        lfs+=("${parts[0]}")
    done
    includes="$(IFS=,; echo "${lfs[*]}")"
    gitea_git "$GITEA_ADMIN_USER" "$admin" -C "$work/source" lfs pull --include "$includes" --exclude ""
    mkdir "$work/seed"
    git -C "$work/source" ls-tree -r --name-only -z HEAD -- "${snapshot[@]}" |
        (cd "$work/source" && tar --null -T - -cf -) | tar -xf - -C "$work/seed"
    add_subsystem_folders "$work/seed"
    git -C "$work/seed" init -qb "$VAULT_BRANCH"
    git -C "$work/seed" lfs install --local >/dev/null
    git -C "$work/seed" add .
    for path in "${lfs[@]:1}"; do
        git -C "$work/seed" ls-files --error-unmatch -- "$path" >/dev/null
        [[ "$(wc -c < "$work/seed/$path")" -gt 200 ]] || pdm_die "Could not download $path."
    done
    gitea_git "$GITEA_ADMIN_USER" "$admin" -C "$work/seed" commit -qm 'Seed the G12 rehearsal'
    gitea_git "$GITEA_ADMIN_USER" "$admin" -C "$work/seed" tag -am 'Approved team templates for the G12 rehearsal' "$ADDIN_TEMPLATES_RELEASE"
    gitea_git "$GITEA_ADMIN_USER" "$admin" -C "$work/seed" push -q "$test_url" "$VAULT_BRANCH" "refs/tags/$ADDIN_TEMPLATES_RELEASE"
elif [[ "$API_CODE" == 200 ]]; then
    GIT_LFS_SKIP_SMUDGE=1 gitea_git "$GITEA_ADMIN_USER" "$admin" clone -q --depth 1 --branch "$VAULT_BRANCH" "$test_url" "$work/seed"
    add_subsystem_folders "$work/seed"
    git -C "$work/seed" add -- '*.txt'
    if ! git -C "$work/seed" diff --cached --quiet; then
        gitea_git "$GITEA_ADMIN_USER" "$admin" -C "$work/seed" commit -qm 'Add G12 subsystem folders'
        gitea_git "$GITEA_ADMIN_USER" "$admin" -C "$work/seed" push -q -o pdm-maintenance origin "$VAULT_BRANCH"
    fi
else
    pdm_die "Could not check the G12 branch ($API_CODE)."
fi

rule="$(jq -n --arg b "$VAULT_BRANCH" '{rule_name:$b, branch_name:$b, enable_push:true, enable_force_push:false}')"
gitea_api GET "$api/branch_protections/$VAULT_BRANCH"
if [[ "$API_CODE" == 404 ]]; then gitea_api_ok POST "$api/branch_protections" "$rule"; fi
[[ "$API_CODE" == 200 || "$API_CODE" == 201 ]] || pdm_die "Could not protect the G12 branch."
bash "$PDM_ROOT/server/hooks/install-hook.sh" "$repo"
webhook="http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/hooks/gitea"
gitea_api_ok GET "$api/hooks"
if ! jq -e --arg u "$webhook" 'any(.[]; .config.url == $u and .active)' <<< "$API_BODY" >/dev/null; then
    body="$(SECRET="$(pdm_secret WEBHOOK_SECRET)" jq -n --arg u "$webhook" --arg b "$VAULT_BRANCH" \
        '{type:"gitea", active:true, events:["push"], branch_filter:$b, config:{url:$u, content_type:"json", secret:env.SECRET}}')"
    gitea_api_ok POST "$api/hooks" "$body"
fi
pdm_log "G12 repo ready: $GITEA_ORG/$repo"

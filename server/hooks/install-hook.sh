#!/usr/bin/env bash
# Installs the PDM pre-receive hook into a repo of the org. Run from your PC:
#   bash server/hooks/install-hook.sh vault            install or update
#   bash server/hooks/install-hook.sh vault --remove   take it out (only for tests)
# Safe to run again. Also writes the hook settings (pdm-hook.env) next to app.ini.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER GITEA_USER GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_INTERNAL_PORT GITEA_ORG \
    GITEA_ADMIN_USER GITEA_BOT_USER PORTAL_GITEA_USER ARCHIVE_DIR PORTAL_INTERNAL_PORT

REPO="${1:-}"
ACTION="${2:-install}"
[[ -n "$REPO" ]] || pdm_die "Usage: install-hook.sh <repo> [--remove]"
[[ "$ACTION" == install || "$ACTION" == --remove ]] || pdm_die "Unknown option $ACTION"
GITEA_BOT_TOKEN="$(pdm_secret GITEA_BOT_TOKEN)"
# The release check asks the portal. Run portal/api/gitea-setup.sh first so the shared secret exists.
HOOK_SHARED_SECRET="$(pdm_secret HOOK_SHARED_SECRET)"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
chmod 700 "$work"
cp "$here/pre-receive" "$work/pre-receive"
cat > "$work/run.sh" <<'EOF'
set -euo pipefail
source ./env.sh
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
repo_dir="$GITEA_DATA_DIR/data/gitea-repositories/${GITEA_ORG,,}/${REPO,,}.git"
[[ -d "$repo_dir" ]] || die "Repo $GITEA_ORG/$REPO not found at $repo_dir"
grep -q 'hooks/${hookname}.d/*' "$repo_dir/hooks/pre-receive" || die "Gitea's pre-receive does not run pre-receive.d hooks"
target="$repo_dir/hooks/pre-receive.d/pdm"
if [[ "$ACTION" == --remove ]]; then
    rm -f "$target"
    echo "[ct] Removed the PDM hook from $GITEA_ORG/$REPO"
    exit 0
fi
conf="$GITEA_CONFIG_DIR/pdm-hook.env"
tmp="$(mktemp)"
printf '%s\n' "GITEA_LOCAL_URL=http://127.0.0.1:$GITEA_INTERNAL_PORT/" "BOT_USER=$GITEA_BOT_USER" \
    "BOT_TOKEN=$GITEA_BOT_TOKEN" "ARCHIVE_DIR=$ARCHIVE_DIR" "ADMIN_USER=$GITEA_ADMIN_USER" "PORTAL_USER=$PORTAL_GITEA_USER" \
    "PORTAL_HOOK_URL=http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/hooks/check" "HOOK_SECRET=$HOOK_SHARED_SECRET" > "$tmp"
install -m 640 -o root -g "$GITEA_USER" "$tmp" "$conf"
rm -f "$tmp"
sed "s#/etc/gitea/pdm-hook.env#$conf#" pre-receive > hook
install -d -m 755 -o "$GITEA_USER" -g "$GITEA_USER" "$repo_dir/hooks/pre-receive.d"
install -m 755 -o "$GITEA_USER" -g "$GITEA_USER" hook "$target"
echo "[ct] PDM hook installed in $GITEA_ORG/$REPO"
EOF
pdm_write_env "$work/env.sh" REPO ACTION GITEA_USER GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_INTERNAL_PORT GITEA_ORG \
    GITEA_ADMIN_USER GITEA_BOT_USER GITEA_BOT_TOKEN PORTAL_GITEA_USER ARCHIVE_DIR PORTAL_INTERNAL_PORT HOOK_SHARED_SECRET
pdm_ct_run_dir "$work" run.sh

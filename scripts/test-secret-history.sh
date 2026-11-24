#!/usr/bin/env bash
set -euo pipefail
source "$(dirname "$0")/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_load_config
pdm_require GITLEAKS_VERSION GITEA_URL GITEA_ORG VAULT_REPO GITEA_BOT_USER

scanner="${1:-gitleaks}"
[[ "$("$scanner" version)" == "$GITLEAKS_VERSION" ]] || pdm_die "Use Gitleaks $GITLEAKS_VERSION."
umask 077
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
scan() {
    "$scanner" git --redact=100 --no-banner --no-color "$@"
}

echo "== Project history"
scan --log-opts="--all --full-history -m" "$PDM_ROOT"
echo "== Staged project changes"
scan --staged "$PDM_ROOT"
echo "== Vault history"
gitea_git "$GITEA_BOT_USER" "$(pdm_secret GITEA_BOT_TOKEN)" clone -q --mirror \
    "${GITEA_URL}$GITEA_ORG/$VAULT_REPO.git" "$work/vault.git"
scan --log-opts="--all --full-history -m" "$work/vault.git"

#!/usr/bin/env bash
# Makes sure the server has a Cloudflare Origin certificate for both sites (15 years, nothing to renew).
# Run from your PC: bash server/cloudflare/origin-cert.sh. server/gitea/run-setup.sh runs it when CLOUDFLARE_PROXY=true.
# The private key is made on the server and never leaves it. Needs CLOUDFLARE_API_TOKEN with SSL and Certificates Edit.
# Safe to run again: it only asks Cloudflare for a new certificate if the current one is missing, wrong or has
# less than a year left.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/../../scripts/lib.sh"
pdm_load_config
pdm_require GITEA_URL PORTAL_URL CT_ADMIN_USER CADDY_ORIGIN_DIR
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }
g="$(pdm_host "$GITEA_URL")"
p="$(pdm_host "$PORTAL_URL")"
d="$CADDY_ORIGIN_DIR"

# Good if the certificate covers both names, matches the key and has more than a year left.
if ct "sudo bash -c $(pdm_quote "test -s $d/cert.pem && test -s $d/key.pem &&
    [ \"\$(stat -c %a:%G $d/key.pem)\" = 640:caddy ] &&
    openssl x509 -in $d/cert.pem -noout -checkend 31536000 >/dev/null &&
    openssl x509 -in $d/cert.pem -noout -ext subjectAltName | grep -q 'DNS:$g' &&
    openssl x509 -in $d/cert.pem -noout -ext subjectAltName | grep -q 'DNS:$p' &&
    [ \"\$(openssl x509 -in $d/cert.pem -noout -pubkey)\" = \"\$(openssl pkey -in $d/key.pem -pubout)\" ]")"; then
    pdm_log "Origin certificate for $g and $p is fine"
    exit 0
fi

pdm_log "Making a new key and asking Cloudflare for an origin certificate"
csr="$(ct "sudo bash -c $(pdm_quote "set -e; install -d -m 750 -o root -g caddy $d
    umask 027; openssl ecparam -name prime256v1 -genkey -noout -out $d/key.pem.new
    # openssl makes the key owner-only, so let the caddy group read it.
    chgrp caddy $d/key.pem.new; chmod 640 $d/key.pem.new
    openssl req -new -key $d/key.pem.new -subj /CN=$g")")"
pdm_cf POST /certificates "$(jq -cn --arg csr "$csr" --arg g "$g" --arg p "$p" \
    '{csr: $csr, hostnames: [$g, $p], request_type: "origin-ecc", requested_validity: 5475}')"
jq -r '.result.certificate' <<< "$CF_BODY" | ct "sudo bash -c $(pdm_quote "set -e; umask 027
    cat > $d/cert.pem.new; chgrp caddy $d/cert.pem.new; chmod 640 $d/cert.pem.new
    [ \"\$(openssl x509 -in $d/cert.pem.new -noout -pubkey)\" = \"\$(openssl pkey -in $d/key.pem.new -pubout)\" ]
    mv -f $d/key.pem.new $d/key.pem; mv -f $d/cert.pem.new $d/cert.pem")"
pdm_log "Origin certificate saved in $d (valid until $(jq -r '.result.expires_on' <<< "$CF_BODY"))"

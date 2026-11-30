#!/usr/bin/env bash
# Installs PostgreSQL, Gitea and Caddy on the server. Run as root by server/gitea/run-setup.sh. Safe to run again.
# Reads env.sh (config values and secrets) from its own folder, which run-setup.sh deletes afterwards.
set -euo pipefail
cd "$(dirname "$0")"
log() { printf '[ct] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
[[ $EUID -eq 0 ]] || die "Run as root"
# shellcheck disable=SC1091
source ./env.sh

KEYS=(GITEA_URL GITEA_VERSION GITEA_SHA256 GITEA_GPG_FINGERPRINT CADDY_VERSION CADDY_GPG_FINGERPRINT
    POSTGRES_MAJOR POSTGRES_PORT GITEA_USER GITEA_DATA_DIR GITEA_CONFIG_DIR GITEA_LFS_DIR GITEA_INTERNAL_PORT
    GITEA_DB_NAME GITEA_DB_USER PORTAL_DB_NAME PORTAL_DB_USER VAULT_BRANCH
    WEBHOOK_ALLOWED_HOSTS PG_SHARED_BUFFERS_MB PG_EFFECTIVE_CACHE_MB PG_WORK_MEM_MB PG_MAINT_WORK_MEM_MB
    PG_MAX_CONNECTIONS GITEA_DB_PASSWORD PORTAL_DB_PASSWORD GITEA_SECRET_KEY GITEA_INTERNAL_TOKEN GITEA_LFS_JWT_SECRET
    GITEA_OAUTH2_JWT_SECRET PORTAL_INTERNAL_PORT PORTAL_MAX_CHECKIN_MB PORTAL_TEST_DB_NAME PORTAL_TEST_DB_USER PORTAL_WEB_DIR
    PORTAL_TEST_DB_PASSWORD ADDIN_UPDATE_DIR CADDY_ADMIN_PORT GITEA_HOST PORTAL_HOST GITEA_MIN_PASSWORD_LENGTH CADDY_PROXY_LINES CADDY_TLS)
for k in "${KEYS[@]}"; do [[ -n "${!k:-}" ]] || die "$k is not set"; done
for k in GITEA_DB_PASSWORD PORTAL_DB_PASSWORD PORTAL_TEST_DB_PASSWORD; do
    [[ "${!k}" =~ ^[A-Za-z0-9]+$ ]] || die "$k must be letters and digits only"
done

export DEBIAN_FRONTEND=noninteractive
apt_opts=(-y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold)

# Prints a template with {{KEY}} filled in. Stops the script if any placeholder is left.
render() {
    local text key
    text="$(cat "$1")"
    for key in "${KEYS[@]}"; do text="${text//\{\{$key\}\}/${!key}}"; done
    [[ "$text" != *'{{'* ]] || die "Unfilled value in $1: $(grep -o '{{[A-Z_]*}}' <<< "$text" | head -1)"
    printf '%s\n' "$text"
}

# Installs content from stdin to a file if it differs. Returns 0 if the file changed.
put_file() {
    local dest="$1" mode="$2" owner="$3" tmp
    tmp="$(mktemp)"
    cat > "$tmp"
    if [[ -f "$dest" ]] && cmp -s "$tmp" "$dest"; then
        rm -f "$tmp"
        chmod "$mode" "$dest"; chown "$owner" "$dest"
        return 1
    fi
    install -m "$mode" -o "${owner%:*}" -g "${owner#*:}" "$tmp" "$dest"
    rm -f "$tmp"
    log "Wrote $dest"
}

log "Packages"
apt-get update -q
apt-get "${apt_opts[@]}" install "postgresql-$POSTGRES_MAJOR" postgresql-client gnupg xz-utils curl git git-lfs \
    debian-keyring debian-archive-keyring apt-transport-https

# PostgreSQL
log "PostgreSQL $POSTGRES_MAJOR"
pg_conf_dir="/etc/postgresql/$POSTGRES_MAJOR/main"
[[ -d "$pg_conf_dir/conf.d" ]] || die "No $pg_conf_dir/conf.d. Is PostgreSQL $POSTGRES_MAJOR installed?"
grep -Eq "^include_dir = 'conf.d'" "$pg_conf_dir/postgresql.conf" || die "postgresql.conf does not read conf.d"
conf="$(render postgres.conf.template)"
if put_file "$pg_conf_dir/conf.d/pdm.conf" 644 postgres:postgres <<< "$conf"; then
    systemctl restart "postgresql@$POSTGRES_MAJOR-main"
fi
systemctl enable --now postgresql
for _ in $(seq 1 30); do runuser -u postgres -- pg_isready -q -p "$POSTGRES_PORT" && break; sleep 1; done
# Passwords go through stdin, never a command line.
runuser -u postgres -- psql -q -v ON_ERROR_STOP=1 -p "$POSTGRES_PORT" -d postgres <<SQL
SELECT format('CREATE ROLE %I LOGIN', '$GITEA_DB_USER') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$GITEA_DB_USER')\gexec
SELECT format('CREATE ROLE %I LOGIN', '$PORTAL_DB_USER') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$PORTAL_DB_USER')\gexec
SELECT format('CREATE ROLE %I LOGIN', '$PORTAL_TEST_DB_USER') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$PORTAL_TEST_DB_USER')\gexec
ALTER ROLE "$GITEA_DB_USER" WITH LOGIN PASSWORD '$GITEA_DB_PASSWORD';
ALTER ROLE "$PORTAL_DB_USER" WITH LOGIN PASSWORD '$PORTAL_DB_PASSWORD';
ALTER ROLE "$PORTAL_TEST_DB_USER" WITH LOGIN PASSWORD '$PORTAL_TEST_DB_PASSWORD';
SELECT format('CREATE DATABASE %I OWNER %I TEMPLATE template0 ENCODING %L LC_COLLATE %L LC_CTYPE %L', '$GITEA_DB_NAME', '$GITEA_DB_USER', 'UTF8', 'en_US.UTF-8', 'en_US.UTF-8')
    WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '$GITEA_DB_NAME')\gexec
SELECT format('CREATE DATABASE %I OWNER %I TEMPLATE template0 ENCODING %L LC_COLLATE %L LC_CTYPE %L', '$PORTAL_DB_NAME', '$PORTAL_DB_USER', 'UTF8', 'en_US.UTF-8', 'en_US.UTF-8')
    WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '$PORTAL_DB_NAME')\gexec
SELECT format('CREATE DATABASE %I OWNER %I TEMPLATE template0 ENCODING %L LC_COLLATE %L LC_CTYPE %L', '$PORTAL_TEST_DB_NAME', '$PORTAL_TEST_DB_USER', 'UTF8', 'en_US.UTF-8', 'en_US.UTF-8')
    WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '$PORTAL_TEST_DB_NAME')\gexec
REVOKE CONNECT ON DATABASE "$PORTAL_TEST_DB_NAME" FROM PUBLIC;
GRANT CONNECT ON DATABASE "$PORTAL_TEST_DB_NAME" TO "$PORTAL_TEST_DB_USER";
REVOKE CONNECT ON DATABASE "$GITEA_DB_NAME" FROM PUBLIC;
REVOKE CONNECT ON DATABASE "$PORTAL_DB_NAME" FROM PUBLIC;
GRANT CONNECT ON DATABASE "$GITEA_DB_NAME" TO "$GITEA_DB_USER";
GRANT CONNECT ON DATABASE "$PORTAL_DB_NAME" TO "$PORTAL_DB_USER";
SQL

# Gitea binary, checked against the pinned SHA256 and the Gitea signing key
bin="/usr/local/bin/gitea-$GITEA_VERSION"
if [[ ! -x "$bin" ]]; then
    log "Downloading Gitea $GITEA_VERSION"
    tmp="$(mktemp -d)"
    trap 'rm -rf "$tmp"' EXIT
    base="https://dl.gitea.com/gitea/$GITEA_VERSION/gitea-$GITEA_VERSION-linux-amd64.xz"
    curl -fsSL --retry 3 -o "$tmp/gitea.xz" "$base"
    curl -fsSL --retry 3 -o "$tmp/gitea.xz.sha256" "$base.sha256"
    curl -fsSL --retry 3 -o "$tmp/gitea.xz.asc" "$base.asc"
    got="$(sha256sum "$tmp/gitea.xz" | cut -d' ' -f1)"
    [[ "$got" == "$GITEA_SHA256" ]] || die "Gitea download SHA256 $got does not match GITEA_SHA256 in config"
    [[ "$(cut -d' ' -f1 "$tmp/gitea.xz.sha256")" == "$GITEA_SHA256" ]] || die "Gitea .sha256 file does not match config"
    export GNUPGHOME="$tmp/gnupg"
    install -d -m 700 "$GNUPGHOME"
    gpg -q --keyserver hkps://keys.openpgp.org --recv-keys "$GITEA_GPG_FINGERPRINT"
    # Signed by a subkey; the last field of VALIDSIG is the primary key fingerprint.
    gpg -q --status-fd 1 --verify "$tmp/gitea.xz.asc" "$tmp/gitea.xz" 2>/dev/null |
        grep -Eq "^\[GNUPG:\] VALIDSIG .* $GITEA_GPG_FINGERPRINT\$" ||
        die "Gitea GPG signature check failed"
    unset GNUPGHOME
    log "SHA256 and GPG signature OK"
    xz -dc "$tmp/gitea.xz" > "$tmp/gitea"
    install -m 755 "$tmp/gitea" "$bin"
fi
gitea_changed=0
if [[ "$(readlink /usr/local/bin/gitea 2>/dev/null)" != "$bin" ]]; then
    ln -sfn "$bin" /usr/local/bin/gitea
    gitea_changed=1
fi
"$bin" --version | grep -q " $GITEA_VERSION " || die "gitea --version does not say $GITEA_VERSION"

# git user and folders, as in the Gitea binary install docs
if ! id "$GITEA_USER" >/dev/null 2>&1; then
    adduser --system --shell /bin/bash --gecos 'Git Version Control' --group --disabled-password \
        --home "/home/$GITEA_USER" "$GITEA_USER"
fi
install -d -m 750 -o "$GITEA_USER" -g "$GITEA_USER" "$GITEA_DATA_DIR" "$GITEA_DATA_DIR/custom" \
    "$GITEA_DATA_DIR/data" "$GITEA_DATA_DIR/log" "$GITEA_LFS_DIR"
install -d -m 750 -o root -g "$GITEA_USER" "$GITEA_CONFIG_DIR"
# Gitea writes an empty authorized_keys here on start, even with SSH off.
install -d -m 700 -o "$GITEA_USER" -g "$GITEA_USER" "/home/$GITEA_USER/.ssh"

conf="$(render app.ini.template)"
put_file "$GITEA_CONFIG_DIR/app.ini" 640 "root:$GITEA_USER" <<< "$conf" && gitea_changed=1
conf="$(render gitea.service.template)"
if put_file /etc/systemd/system/gitea.service 644 root:root <<< "$conf"; then
    systemctl daemon-reload
    gitea_changed=1
fi
systemctl enable gitea
if ((gitea_changed)) || ! systemctl is-active --quiet gitea; then
    log "Starting Gitea"
    systemctl restart gitea
fi
for _ in $(seq 1 60); do
    curl -fsS "http://127.0.0.1:$GITEA_INTERNAL_PORT/api/healthz" >/dev/null 2>&1 && break
    sleep 1
done
curl -fsS "http://127.0.0.1:$GITEA_INTERNAL_PORT/api/healthz" >/dev/null || die "Gitea did not come up. See: journalctl -u gitea"
log "Gitea $GITEA_VERSION is up on 127.0.0.1:$GITEA_INTERNAL_PORT"

# Caddy from the official apt repo, held at the pinned version
keyring=/usr/share/keyrings/caddy-stable-archive-keyring.gpg
if [[ ! -s "$keyring" ]]; then
    log "Adding the Caddy apt repo"
    curl -1sLf https://dl.cloudsmith.io/public/caddy/stable/gpg.key | gpg --dearmor --yes -o "$keyring.tmp"
    mv -f "$keyring.tmp" "$keyring"
fi
fpr="$(gpg --show-keys --with-colons "$keyring" 2>/dev/null | awk -F: '/^fpr/ {print $10; exit}')"
[[ "$fpr" == "$CADDY_GPG_FINGERPRINT" ]] || { rm -f "$keyring"; die "Caddy repo key $fpr does not match CADDY_GPG_FINGERPRINT"; }
chmod o+r "$keyring"
caddy_list="deb [signed-by=$keyring] https://dl.cloudsmith.io/public/caddy/stable/deb/debian any-version main"
put_file /etc/apt/sources.list.d/caddy-stable.list 644 root:root <<< "$caddy_list" && apt-get update -q
if [[ "$(dpkg-query -W -f='${Version}' caddy 2>/dev/null)" != "$CADDY_VERSION" ]]; then
    log "Installing Caddy $CADDY_VERSION"
    apt-mark unhold caddy >/dev/null 2>&1 || true
    apt-get "${apt_opts[@]}" install --allow-change-held-packages "caddy=$CADDY_VERSION"
fi
apt-mark hold caddy >/dev/null
# The web app is put here by portal/web/run-deploy.sh.
install -d -m 755 -o root -g root "$PORTAL_WEB_DIR" "$PORTAL_WEB_DIR/releases"
# Retry if the network is late during a reboot.
install -d -m 755 /etc/systemd/system/caddy.service.d
if put_file /etc/systemd/system/caddy.service.d/pdm.conf 644 root:root <<'EOF'
[Service]
Restart=on-failure
RestartSec=3s
EOF
then
    systemctl daemon-reload
fi

if [[ "$CADDY_TLS" == tls* ]]; then
    read -r _ tls_cert tls_key <<< "$CADDY_TLS"
    runuser -u caddy -- test -r "$tls_cert" && runuser -u caddy -- test -r "$tls_key" ||
        die "Caddy cannot read $tls_cert or $tls_key. Run server/cloudflare/origin-cert.sh"
fi
conf="$(render Caddyfile.template)"
if put_file /etc/caddy/Caddyfile 644 root:root <<< "$conf"; then
    caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null 2>&1 || die "Caddyfile is not valid"
    systemctl enable caddy
    systemctl restart caddy
fi
systemctl enable --now caddy
# The certificate only comes once DNS points here, so a missing one is a warning, not a stop.
ok=0
for _ in $(seq 1 30); do
    # The Cloudflare Origin certificate is only trusted by Cloudflare, so skip the trust check for it here.
    insecure=()
    [[ "$CADDY_TLS" != tls* ]] || insecure=(-k)
    curl -fsS "${insecure[@]}" --resolve "$GITEA_HOST:443:127.0.0.1" "https://$GITEA_HOST/api/healthz" >/dev/null 2>&1 && { ok=1; break; }
    sleep 2
done
if ((ok)); then log "Caddy serves https://$GITEA_HOST ($([[ "$CADDY_TLS" == tls* ]] && echo "Cloudflare Origin certificate" || echo "Let's Encrypt certificate"))"
else log "WARNING: no valid certificate for $GITEA_HOST yet. Check DNS, then: journalctl -u caddy"; fi

# fail2ban for Gitea sign in. Generous limits, because a whole school shares one public IP.
put_file /etc/fail2ban/filter.d/pdm-gitea.local 644 root:root <<'EOF' || true
[Definition]
failregex = .*(Failed authentication attempt|invalid credentials|Attempted access of unknown user).* from <HOST>
ignoreregex =
journalmatch = _SYSTEMD_UNIT=gitea.service
EOF
# Behind Cloudflare a firewall ban would block Cloudflare itself, so bans go to Cloudflare's IP block list.
# The token sits in a root-only file and never on a command line.
if [[ -n "${CLOUDFLARE_ZONE_ID:-}" ]]; then
    [[ -n "${CLOUDFLARE_F2B_TOKEN:-}" ]] || die "CLOUDFLARE_F2B_TOKEN is not set"
    put_file /etc/fail2ban/pdm-cloudflare.hdr 600 root:root <<< "Authorization: Bearer $CLOUDFLARE_F2B_TOKEN" || true
    put_file /etc/fail2ban/action.d/pdm-cloudflare.conf 644 root:root <<'EOF' || true
[Definition]
actionstart =
actionstop =
actioncheck =
_cf = https://api.cloudflare.com/client/v4/zones/<cfzone>/firewall/access_rules/rules
actionban = curl -sS -o /dev/null --max-time 20 -X POST -H @/etc/fail2ban/pdm-cloudflare.hdr -H "Content-Type: application/json" --data '{"mode":"block","configuration":{"target":"<cftarget>","value":"<ip>"},"notes":"fail2ban <name>"}' "<_cf>"
actionunban = id=$(curl -sS --max-time 20 -G -H @/etc/fail2ban/pdm-cloudflare.hdr --data-urlencode "configuration.value=<ip>" "<_cf>" | jq -r '.result[0].id // empty'); [ -z "$id" ] || curl -sS -o /dev/null --max-time 20 -X DELETE -H @/etc/fail2ban/pdm-cloudflare.hdr "<_cf>/$id"

[Init]
cftarget = ip

[Init?family=inet6]
cftarget = ip6
EOF
    ban_line="action = pdm-cloudflare[cfzone=$CLOUDFLARE_ZONE_ID]"
else
    rm -f /etc/fail2ban/pdm-cloudflare.hdr
    ban_line="banaction = nftables-multiport"
fi
put_file /etc/fail2ban/jail.d/pdm-gitea.conf 644 root:root <<EOF || true
[pdm-gitea]
enabled = true
filter = pdm-gitea
backend = systemd
port = http,https
$ban_line
maxretry = 10
findtime = 10m
bantime = 30m
ignoreip = 127.0.0.1/8 ::1 100.64.0.0/10
EOF
systemctl reload-or-restart fail2ban

log "Versions: gitea $("$bin" --version | awk '{print $3}'), caddy $(dpkg-query -W -f='${Version}' caddy), postgresql $(dpkg-query -W -f='${Version}' "postgresql-$POSTGRES_MAJOR")"
log "Done"

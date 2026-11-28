#!/usr/bin/env bash
# Base setup inside the PDM container. Run as root by infra/container/run-base.sh. Safe to run again.
# Values are passed by run-base.sh.
set -euo pipefail
log() { printf '[ct] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
for v in TIMEZONE CT_ADMIN_USER CT_SUBNET CT_GATEWAY SSH_PORT GITEA_PUBLIC_PORT PORTAL_PUBLIC_PORT ADDIN_UPDATE_PORT; do
    [[ -n "${!v:-}" ]] || die "$v is not set"
done
[[ $EUID -eq 0 ]] || die "Run as root"

export DEBIAN_FRONTEND=noninteractive
apt_opts=(-y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold)

log "Updating packages"
apt-get update -q
apt-get "${apt_opts[@]}" full-upgrade
apt-get "${apt_opts[@]}" install unattended-upgrades apt-listchanges locales chrony curl git git-lfs jq \
    nftables fail2ban python3-systemd sudo openssh-server ca-certificates
apt-get -y autoremove

log "Locale and time zone"
if ! grep -q '^en_US.UTF-8 UTF-8' /etc/locale.gen; then
    sed -i 's/^# *en_US.UTF-8 UTF-8/en_US.UTF-8 UTF-8/' /etc/locale.gen
    locale-gen
fi
update-locale LANG=en_US.UTF-8
timedatectl set-timezone "$TIMEZONE" 2>/dev/null || ln -sf "/usr/share/zoneinfo/$TIMEZONE" /etc/localtime
# Unprivileged containers share hera's clock and may not set it, so chrony only watches (-x).
sed -i 's/^DAEMON_OPTS=.*/DAEMON_OPTS="-F 1 -x"/' /etc/default/chrony
systemctl enable chrony
systemctl restart chrony

log "Security updates every day"
cat > /etc/apt/apt.conf.d/20auto-upgrades <<'EOF'
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
EOF
# Debian's default 50unattended-upgrades only picks the security archive. Keep it that way.
grep -q 'label=Debian-Security' /etc/apt/apt.conf.d/50unattended-upgrades ||
    die "50unattended-upgrades no longer lists Debian-Security, check it by hand"
systemctl enable --now unattended-upgrades

log "Admin user $CT_ADMIN_USER"
if ! id "$CT_ADMIN_USER" >/dev/null 2>&1; then
    adduser --disabled-password --gecos "" "$CT_ADMIN_USER"
fi
usermod -aG sudo "$CT_ADMIN_USER"
home="$(getent passwd "$CT_ADMIN_USER" | cut -d: -f6)"
install -d -m 700 -o "$CT_ADMIN_USER" -g "$CT_ADMIN_USER" "$home/.ssh"
# Copy root's keys (put there by pct create) and keep any the admin already has.
if [[ -s /root/.ssh/authorized_keys ]]; then
    touch "$home/.ssh/authorized_keys"
    while IFS= read -r key; do
        [[ -z "$key" ]] || grep -qxF "$key" "$home/.ssh/authorized_keys" || echo "$key" >> "$home/.ssh/authorized_keys"
    done < /root/.ssh/authorized_keys
fi
[[ -s "$home/.ssh/authorized_keys" ]] || die "No SSH key for $CT_ADMIN_USER, not locking down SSH"
chown "$CT_ADMIN_USER:$CT_ADMIN_USER" "$home/.ssh/authorized_keys"
chmod 600 "$home/.ssh/authorized_keys"
# Key only account with no password, so sudo must not ask for one.
echo "$CT_ADMIN_USER ALL=(ALL:ALL) NOPASSWD:ALL" > /etc/sudoers.d/pdm-admin
chmod 440 /etc/sudoers.d/pdm-admin
visudo -cq

log "SSH: keys only, no root login"
cat > /etc/ssh/sshd_config.d/10-pdm.conf <<EOF
Port $SSH_PORT
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
PubkeyAuthentication yes
X11Forwarding no
EOF
sshd -t
# The template enables both ssh.socket and ssh.service, which fight over the port. Keep the service.
if systemctl is-enabled --quiet ssh.socket 2>/dev/null; then
    systemctl disable --now ssh.socket
    systemctl enable ssh.service
    systemctl restart ssh.service
else
    systemctl enable ssh.service
    systemctl reload-or-restart ssh.service
fi

log "Firewall"
cat > /etc/nftables.conf <<EOF
#!/usr/sbin/nft -f
# 6147 PDM container firewall. Written by infra/container/base.sh, do not edit by hand.
flush ruleset

table inet filter {
    chain input {
        type filter hook input priority filter; policy drop;
        iif "lo" accept
        ct state established,related accept
        ct state invalid drop
        ip protocol icmp accept
        ip6 nexthdr ipv6-icmp accept
        ip saddr $CT_SUBNET tcp dport { $SSH_PORT, $PORTAL_PUBLIC_PORT, $GITEA_PUBLIC_PORT, $ADDIN_UPDATE_PORT } counter accept
        counter comment "dropped"
    }
    chain forward {
        type filter hook forward priority filter; policy drop;
    }
    chain output {
        type filter hook output priority filter; policy accept;
    }
}
EOF
nft -c -f /etc/nftables.conf
systemctl enable nftables
nft -f /etc/nftables.conf

log "fail2ban for SSH"
cat > /etc/fail2ban/jail.d/pdm-sshd.conf <<EOF
[sshd]
enabled = true
port = $SSH_PORT
backend = systemd
banaction = nftables-multiport
# Tailscale traffic arrives from the gateway and WireGuard traffic from its server, so banning either locks everyone out.
ignoreip = 127.0.0.1/8 ::1 $CT_GATEWAY ${SSH_TRUSTED_IPS:-}
EOF
systemctl enable fail2ban
systemctl restart fail2ban

log "Base setup done"

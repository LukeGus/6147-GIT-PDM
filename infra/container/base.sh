#!/usr/bin/env bash
# Base setup on the PDM server. Run as root by infra/container/run-base.sh. Safe to run again.
# Values are passed by run-base.sh.
set -euo pipefail
log() { printf '[srv] %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
for v in TIMEZONE CT_HOSTNAME CT_ADMIN_USER ADMIN_INTERFACE DATA_DISK DATA_MOUNT DATA_BIND_DIRS; do
    [[ -n "${!v:-}" ]] || die "$v is not set"
done
[[ $EUID -eq 0 ]] || die "Run as root"

export DEBIAN_FRONTEND=noninteractive
apt_opts=(-y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold)

log "Updating packages"
apt-get update -q
apt-get "${apt_opts[@]}" full-upgrade
apt-get "${apt_opts[@]}" install unattended-upgrades apt-listchanges locales chrony curl git git-lfs jq \
    nftables fail2ban python3-systemd sudo ca-certificates rsync e2fsprogs
# Our nftables rules replace ufw.
if dpkg -s ufw >/dev/null 2>&1; then
    ufw --force disable || true
    apt-get -y purge ufw
fi
apt-get -y autoremove

log "Host name, locale and time zone"
hostnamectl set-hostname "$CT_HOSTNAME"
if ! grep -q '^en_US.UTF-8 UTF-8' /etc/locale.gen; then
    sed -i 's/^# *en_US.UTF-8 UTF-8/en_US.UTF-8 UTF-8/' /etc/locale.gen
    locale-gen
fi
update-locale LANG=en_US.UTF-8
timedatectl set-timezone "$TIMEZONE"
sed -i 's/^DAEMON_OPTS=.*/DAEMON_OPTS="-F 1"/' /etc/default/chrony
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
# Login is Tailscale SSH only, so the account has no password and sudo must not ask for one.
echo "$CT_ADMIN_USER ALL=(ALL:ALL) NOPASSWD:ALL" > /etc/sudoers.d/pdm-admin
chmod 440 /etc/sudoers.d/pdm-admin
visudo -cq

log "OpenSSH off (admin login is Tailscale SSH)"
systemctl disable --now ssh.socket ssh.service 2>/dev/null || true

log "Data disk $DATA_DISK on $DATA_MOUNT"
[[ -b "$DATA_DISK" ]] || die "$DATA_DISK is not a disk. Attach the volume first."
fstype="$(blkid -o value -s TYPE "$DATA_DISK" || true)"
if [[ -z "$fstype" ]]; then
    # Never format a disk that has partitions or anything else on it.
    [[ "$(lsblk -no NAME "$DATA_DISK" | wc -l)" == 1 ]] || die "$DATA_DISK has partitions, not formatting it"
    log "Formatting $DATA_DISK (it has no file system)"
    mkfs.ext4 -q -L pdm-data "$DATA_DISK"
    fstype=ext4
fi
[[ "$fstype" == ext4 ]] || die "$DATA_DISK has $fstype, expected ext4"
uuid="$(blkid -o value -s UUID "$DATA_DISK")"
install -d -m 755 "$DATA_MOUNT"
fstab_line="UUID=$uuid $DATA_MOUNT ext4 defaults 0 2"
grep -qF "$fstab_line" /etc/fstab || { sed -i "\# $DATA_MOUNT ext4 #d" /etc/fstab; echo "$fstab_line" >> /etc/fstab; }
mountpoint -q "$DATA_MOUNT" || mount "$DATA_MOUNT"
for dir in $DATA_BIND_DIRS; do
    [[ "$dir" == /* && "$dir" != / ]] || die "Bad folder in DATA_BIND_DIRS: $dir"
    src="$DATA_MOUNT$dir"
    install -d "$src"
    if [[ -d "$dir" ]] && ! mountpoint -q "$dir" && [[ -n "$(ls -A "$dir")" ]]; then
        log "Moving what is already in $dir onto the data disk"
        rsync -aHAX "$dir/" "$src/"
        rm -rf "${dir:?}"/*
    fi
    install -d "$dir"
    line="$src $dir none bind,x-systemd.requires-mounts-for=$DATA_MOUNT 0 0"
    grep -qF "$line" /etc/fstab || echo "$line" >> /etc/fstab
    mountpoint -q "$dir" || mount "$dir"
done
systemctl daemon-reload

log "Firewall"
# With CLOUDFLARE_IPS set, the websites only take connections from Cloudflare. Admin access stays on Tailscale.
v4="" v6=""
for r in ${CLOUDFLARE_IPS:-}; do
    if [[ "$r" == *:* ]]; then v6+="${v6:+, }$r"; else v4+="${v4:+, }$r"; fi
done
nl=$'\n        '
if [[ -n "$v4" ]]; then
    web_rules="ip saddr { $v4 } tcp dport { 80, 443 } counter accept comment \"Cloudflare\""
    [[ -z "$v6" ]] || web_rules+="${nl}ip6 saddr { $v6 } tcp dport { 80, 443 } counter accept comment \"Cloudflare\""
else
    web_rules="tcp dport { 80, 443 } counter accept${nl}udp dport 443 counter accept"
fi
cat > /etc/nftables.conf <<EOF
#!/usr/sbin/nft -f
# 6147 PDM server firewall. Written by infra/container/base.sh, do not edit by hand.
# Only our own table is replaced, so the rules Tailscale adds stay in place.
table inet pdm
delete table inet pdm

table inet pdm {
    chain input {
        type filter hook input priority filter; policy drop;
        iif "lo" accept
        ct state established,related accept
        ct state invalid drop
        iifname "$ADMIN_INTERFACE" accept
        ip protocol icmp accept
        ip6 nexthdr ipv6-icmp accept
        udp sport 67 udp dport 68 accept
        $web_rules
        udp dport 41641 accept comment "Tailscale direct"
        counter comment "dropped"
    }
    chain forward {
        type filter hook forward priority filter; policy drop;
    }
}
EOF
nft -c -f /etc/nftables.conf
systemctl enable nftables
nft -f /etc/nftables.conf

log "fail2ban"
# No OpenSSH, so the Debian sshd jail has nothing to watch. The Gitea jail is added by server/gitea/setup.sh.
cat > /etc/fail2ban/jail.d/pdm-sshd.conf <<'EOF'
[sshd]
enabled = false
EOF
systemctl enable fail2ban
systemctl restart fail2ban

log "Base setup done"

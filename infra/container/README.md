# infra/container

Base setup for the PDM server (the Vultr VPS).

- `base.sh`: updates, time zone, admin user, data disk and bind mounts, firewall, fail2ban. Runs on the server.
- `run-base.sh`: sends `base.sh` to the server over Tailscale SSH and runs it. Run this one from your PC.
- `check.sh`: proves the setup works, optionally after a reboot.

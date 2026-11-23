# infra/container

Scripts for inside CT 104.

- `base.sh`: updates, admin user, SSH, firewall, fail2ban. Runs inside the CT.
- `run-base.sh`: sends `base.sh` to the CT and runs it. Run this one from your PC.
- `check.sh`: proves the setup works, optionally after a reboot.

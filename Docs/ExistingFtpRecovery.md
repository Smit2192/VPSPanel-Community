# Existing FTP account recovery

Older panel installers forced `chroot_local_user=YES` and `allow_writeable_chroot=NO` globally, which can reject existing accounts with writable login directories. The updated installer preserves those settings and an existing `user_config_dir`. New panel accounts use their own per-user chroot settings.

Before changing the VPS, save `/etc/vsftpd.conf` and inspect `/etc/vsftpd.conf.vps-panel-backup`, which contains the pre-install settings when available. Do not change ownership recursively on existing site directories.

For an existing account that should remain jailed with a writable root, set `allow_writeable_chroot=YES` only in that account's configuration under the active `user_config_dir`. Keep the panel account settings unchanged. Restart vsftpd after editing and reconnect. This fixes the writable-chroot error; it does not diagnose unrelated authentication failures.

## Panel-created project users

The provisioning helper now owns each FTP home and its `incoming` and `incoming/app` directories with that FTP account (mode 0750). Its per-user configuration sets `chroot_local_user=YES`, `allow_writeable_chroot=YES`, and does not require TLS for login or transfers. Website HTTPS remains independent. Ownership updates are nonrecursive; symbolic links in these managed directories are rejected on provisioning retries.

Publish and install the updated helper to apply this to newly provisioned accounts. Existing accounts need their home ownership and per-user `allow_writeable_chroot` setting updated, or their setup reapplied through provisioning. No changes to unrelated FTP users are required.

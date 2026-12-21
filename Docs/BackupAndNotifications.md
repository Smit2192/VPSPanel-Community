# Email alerts, panel recovery and VPS export

## Install the update

Publish the web project to a **separate staging directory**, then run its bundled `install-panel.sh` on the VPS. The installer stops the panel, applies SQL Server migrations from the staged release, and copies the new assemblies after migration succeeds. It installs the snapshot helper plus `gnupg`/`tar`, sets its exact no-arguments sudo rule, and increases Nginx upload size to 129 MB. Back up the database before upgrading.

Existing installations that only copy DLLs must also update the helper, sudo rule and Nginx upload limit. Use the installer to keep these synchronized. The web process remains unprivileged. Snapshot storage is root-owned mode 0700 at `/var/lib/vps-panel-snapshots`, outside the panel user's writable state directory. Snapshot actions require the Administrators role and creation/deletion require antiforgery tokens.

## Email

Open **Administration ? Email alerts**. Configure a hostname, port (typically 587), STARTTLS, sender, up to 20 recipients and optional username/app password. SMTP passwords are encrypted with the existing panel credential vault. A blank password preserves the saved password; Remove password clears it. Never enter a password in a hostname or URL.

Save, then press **Send test email**. SMTP acceptance does not prove inbox delivery. STARTTLS is supported; implicit TLS on 465 and OAuth-only SMTP authentication are not supported by this transport. Plain SMTP is intended only for a trusted local relay.

New Created/Escalated events and optionally Recovered events are delivered by the monitoring worker. Critical-only filters apply. The delivery cursor is persisted after successful sending, failed delivery retries after five minutes, and enabling starts from the current event cursor rather than replaying historical alerts. SMTP delivery is at-least-once: interrupted delivery or partial recipient rejection may result in duplicates. Do not run multiple panel instances/workers against this database; the mutation/recovery gate is local to one process.

## Panel backup and restore

**Administration ? Backup & recovery ? Panel backup** exports every EF-managed panel table, including Identity users/roles, project and component configuration, encrypted credentials, deployment records, monitoring settings/history, SMTP settings and audit records. The export captures a consistent SQL transaction. No other SQL databases are exported.

The `.vpsbak` format uses AES-256-GCM authenticated encryption and PBKDF2-HMAC-SHA256 (600,000 iterations, unique 16-byte salt and 12-byte nonce). The whole package, including the source credential key, is password-encrypted. The password must be 14?256 characters and is never stored. Keep an offline copy of the password. The web workflow supports archives up to 128 MB and conservatively limits export size in memory; use SQL Server native backup for larger databases.

A panel backup does **not** include host environment files, Data Protection keys, deployed application files, TLS private keys or SQL Server instance settings. These are host-specific files covered by the separate root-filesystem export when they are on that filesystem. Keep `/etc/vps-deployment-panel/panel.env` and `/var/lib/vps-deployment-panel/dpkeys` in protected disaster-recovery storage as well. The environment's database connection string must point to the intended destination database before using restore. Never restore production secrets into an untrusted machine.

To restore:
1. Download a fresh backup of the destination panel first.
2. Ensure no Queued/Running provisioning jobs remain. Stop any other panel instances and deployment automation.
3. Install the same panel database schema version. Bootstrap an administrator on a new host if necessary.
4. Upload the `.vpsbak`, supply its password, and inspect the preview.
5. Re-enter the password and type `RESTORE`. The preview is bound to the current administrator and expires after 15 minutes or a panel restart.
6. Sign in using an administrator from the restored backup. Existing sessions are invalidated through rotated security stamps. Review SMTP settings and enable email delivery again.

Restore validates the table set, schema migrations, columns and values before deleting data, then deletes/inserts in dependency order in one SQL transaction, preserving identity keys and checking constraints. A failure rolls back all database changes. Credentials are decrypted with the archive's source key and re-encrypted with the destination panel key. The database login needs SELECT/DELETE/INSERT/bulk-copy permissions on panel tables. Restore does not automatically reconcile Linux users, services, deployed files or DNS; these remain on the host. Restored project configuration must match the server, or be reconciled through the project's provisioning workflow.

## VPS filesystem export

**Create VPS export** starts a separate root-owned transient systemd worker. It runs GNU tar with numeric owners, ACLs, extended attributes and compression, encrypting the stream with GnuPG AES256. The password travels through stdin, then exists briefly in a root-only job file; it is removed when the worker finishes or a stopped job is inspected. Passwords are never command-line arguments.

Only one export may run at once and at most three are retained. Creation requires 3 GB free; the worker stops if free space falls below 2 GB, and has a six-hour limit. Refresh the page for status. Download Ready exports and delete older server copies when no longer needed. Large downloads stream without loading the archive into web-server memory.

This is a **live root-filesystem archive**, not a provider snapshot, block-device image or guaranteed application-consistent backup. `/proc`, `/sys`, `/dev`, `/run`, `/tmp`, `/var/tmp`, `/mnt`, `/media`, export storage and separate mounted filesystems are excluded. This is particularly important on WSL: Windows drives under `/mnt` are not exported. Separate `/home`, `/boot`, application-data or database volumes require their own backups. Remote SQL Server is not captured. Back up each database using its own backup tools and quiesce applications if point-in-time consistency is required. Bootloader/partition tables and provider metadata are not included.

Decrypt on a trusted recovery machine:

```bash
gpg --output rootfs.tar.gz --decrypt vps-rootfs-ID.tar.gz.gpg
tar -tzf rootfs.tar.gz
```

Restore OS files from a rescue environment onto an explicitly mounted target, not over the running panel. Preserve ownership/ACLs/xattrs, restore databases using their native backup tooling, then repair bootloader/mount/network configuration for the destination. No web endpoint extracts arbitrary archives into the live VPS. A true bootable/provider disk snapshot requires integration with the specific VPS provider and is not implemented by this file export.

## Interface contract

All endpoints below require an authenticated Administrators user. All POSTs require an antiforgery token. Backups responses are `no-store`. Validation failures redirect to the page with a safe error; successful configuration mutations redirect with a status message. Backup creation/preview/restore and SMTP tests are rate limited to six requests per five minutes per administrator.

| Method | Route | Input / result |
|---|---|---|
| GET | /Notifications | Settings form with no password value |
| POST | /Notifications/Save | SMTP settings; blank password preserves existing secret |
| POST | /Notifications/Test | Sends one email using saved settings |
| GET | /Backups | Backup forms and server export states |
| POST | /Backups/Export | `password`; downloads `.vpsbak` |
| POST | /Backups/Preview | multipart `archive`, `password`; validated preview + owner-bound token |
| POST | /Backups/Restore | `restoreToken`, `password`, `confirmation=RESTORE`; transactional replacement and sign out |
| POST | /Backups/CreateSnapshot | `password`, `acknowledge=true`; starts background export |
| GET | /Backups/DownloadSnapshot?id=? | Streams a Ready encrypted archive; unavailable returns 409 |
| POST | /Backups/DeleteSnapshot | `id`; only Ready/Failed archives may be removed |

The separate snapshot helper accepts only fixed operations (`list`, `create`, `download`, `delete`), validates 32-character hex job IDs, accepts no user-selected paths and executes no shell strings. Its internal worker mode is deliberately excluded by the no-arguments sudo rule.

## Verification performed

- Web project compiles, including all Razor views.
- 30 .NET tests pass, covering existing behavior plus encryption round-trips, wrong-password/tamper rejection, recipient validation, event filtering, owner-bound restore previews, malformed backup rejection and snapshot identifier validation.
- Four unprivileged Python helper tests pass; snapshot helper syntax and JavaScript syntax checks pass.
- EF reports no pending model changes; a SQL upgrade script is included as `Docs/EmailAlertDelivery.sql`.
- Live SMTP, Linux/systemd/GnuPG execution, browser rendering and a real SQL backup/restore are not verified in this Windows session. LocalDB configuration access failed. The existing transitive `System.Security.Cryptography.Pkcs` 9.0.4 vulnerability warnings remain. The installed EF CLI is 9.0.6 and warns that it is older than the 10.0.9 runtime.

# Local WSL environment

The local development environment uses the `Ubuntu-24.04` WSL 2 distribution,
.NET 10 SDK, SQL Server 2025 Developer, and systemd. SQL Server installation
follows the [Microsoft Ubuntu installation guide](https://learn.microsoft.com/en-us/sql/linux/quickstart-install-connect-ubuntu?view=sql-server-ver17).
This is a local development environment, not a production VPS installation.

Open `https://localhost:5443`. The local certificate is self-signed, so the
browser will show a certificate warning. Retrieve login details in PowerShell:

```powershell
wsl -d Ubuntu-24.04 -u panel-dev -- cat /home/panel-dev/panel-login.txt
```

After a Windows restart or `wsl --shutdown`, start the panel from the repository:

```powershell
.\scripts\Start-WslPanel.ps1
```

Pass `-Distribution Ubuntu` if your WSL distribution is registered as `Ubuntu`.

The launcher starts a hidden `sleep infinity` WSL process to keep the distribution
alive when terminal commands finish. Enabled systemd services alone did not keep
this WSL instance running. To stop the entire local environment, run
`wsl --terminate Ubuntu-24.04`; this stops all processes in that distribution.

The application runs as `panel-dev` with systemd service `vps-panel-wsl`.
The published application is `/home/panel-dev/panel-publish` and its Linux
source copy can be kept under `/home/panel-dev/VPSPanel`. Changes in the Windows
workspace are not automatically synchronized to the Linux copy.

```powershell
wsl -d Ubuntu-24.04 -u root -- systemctl status vps-panel-wsl --no-pager
wsl -d Ubuntu-24.04 -u root -- journalctl -u vps-panel-wsl -n 50 --no-pager
wsl -d Ubuntu-24.04 -u root -- systemctl restart vps-panel-wsl
wsl -d Ubuntu-24.04 -u root -- systemctl stop vps-panel-wsl
```

Secrets are in root-only `/etc/vps-panel-wsl/panel.env`; the SQL administrator
password is in `/etc/vps-panel-wsl/sql-admin-password`. Do not copy these files
into the repository. Data Protection keys and the local HTTPS certificate are
under `/home/panel-dev/panel-state`. Preserve these and the SQL database when
updating the application.

`scripts/setup-wsl-local-runtime.py` initializes a fresh environment after the
SDK, SQL Server, and `mssql-tools18` are installed and the application has been
published. It refuses to overwrite an existing environment file. It initially
grants the database user migration rights and enables startup migrations for
the first launch. After a successful health check it removes bootstrap settings,
disables automatic migrations, and reduces the database user to data read/write
and execute permissions. `--finalize` can repeat this final cleanup for an existing
environment. Future schema updates require a separate migration
step with schema privileges.

Provisioning remains disabled in this local setup. The restricted root-owned
`/usr/local/sbin/vps-panel-helper` is installed to support project cleanup and
backup creation. `/etc/sudoers.d/vps-panel-wsl-helper` permits `panel-dev` to run
only this helper with no command arguments. Requests use validated JSON on stdin.
The `vpspanel` system account/group owns backup archive access; `panel-dev` is a
member of that group so backups can be downloaded. Archives stay under
`/srv/vps-panel/archives` for seven days. The web process still runs as `panel-dev`.

Nginx, FTP, and Docker are not installed by this development setup; use the
documented VPS installer when testing those server operations. Never grant the
web account general passwordless sudo. A missing helper or failed invocation
keeps the project record and reports installation/permission guidance instead
of silently removing database records.

#!/usr/bin/env python3
"""Configure a local WSL panel after installing .NET, SQL Server and sqlcmd.

Run as root inside WSL. Requires /home/panel-dev/panel-publish.
Secrets remain in Linux files; this script does not print passwords.
"""
import base64
import os
from pathlib import Path
import secrets
import string
import subprocess
import ssl
import sys
import time
import urllib.request


# Community change: generate every character independently.
def random_password():
    groups = (string.ascii_uppercase, string.ascii_lowercase, string.digits, "!_-")
    alphabet = "".join(groups)
    while True:
        value = "".join(secrets.choice(alphabet) for _ in range(40))
        if all(any(c in group for c in value) for group in groups):
            return value


def run(*args, **kwargs):
    subprocess.run(args, check=True, **kwargs)


def protected(path, content, mode=0o600):
    path = Path(path)
    path.write_text(content, encoding="utf-8")
    path.chmod(mode)


def finalize(config, sa_password):
    for attempt in range(60):
        try:
            with urllib.request.urlopen("https://127.0.0.1:5443/healthz",
                    context=ssl._create_unverified_context(), timeout=2) as response:
                if response.status == 200:
                    break
        except (OSError, urllib.error.URLError):
            pass
        time.sleep(2)
    else:
        raise SystemExit("Panel did not become ready; inspect journalctl -u vps-panel-wsl.")
    environment = (config / "panel.env").read_text(encoding="utf-8")
    environment = "\n".join(line for line in environment.splitlines()
        if not line.startswith("PANEL_BOOTSTRAP_ADMIN_"))
    environment = environment.replace("Database__ApplyMigrationsOnStartup=true",
        "Database__ApplyMigrationsOnStartup=false")
    protected(config / "panel.env", environment + "\n")
    run("/opt/mssql-tools18/bin/sqlcmd", "-S", "127.0.0.1", "-U", "sa", "-C", "-b",
        "-d", "vps_deployment_panel", "-Q",
        "IF IS_ROLEMEMBER('db_owner', 'panel_app') = 1 ALTER ROLE db_owner DROP MEMBER panel_app; "
        "ALTER ROLE db_datareader ADD MEMBER panel_app; "
        "ALTER ROLE db_datawriter ADD MEMBER panel_app; GRANT EXECUTE TO panel_app;",
        env={**os.environ, "SQLCMDPASSWORD": sa_password})
    run("systemctl", "restart", "vps-panel-wsl")


if os.geteuid() != 0:
    raise SystemExit("Run inside WSL as root.")
config = Path("/etc/vps-panel-wsl")
config.mkdir(mode=0o700, exist_ok=True)
if "--finalize" in sys.argv:
    finalize(config, (config / "sql-admin-password").read_text().strip())
    raise SystemExit(0)
if (config / "panel.env").exists():
    raise SystemExit("Existing configuration found; refusing to replace secrets.")
sa_password = random_password()
db_password = random_password()
admin_password = random_password()
protected(config / "sql-admin-password", sa_password + "\n")
run("/opt/mssql/bin/mssql-conf", "-n", "setup", env={**os.environ,
    "ACCEPT_EULA": "Y", "MSSQL_PID": "Developer", "MSSQL_SA_PASSWORD": sa_password})
run("/opt/mssql/bin/mssql-conf", "set", "network.ipaddress", "127.0.0.1")
run("/opt/mssql/bin/mssql-conf", "set", "memory.memorylimitmb", "2048")
run("systemctl", "restart", "mssql-server")
sql = (
    "CREATE DATABASE vps_deployment_panel;\nGO\n"
    f"CREATE LOGIN panel_app WITH PASSWORD = '{db_password}';\nGO\n"
    "USE vps_deployment_panel;\n"
    "CREATE USER panel_app FOR LOGIN panel_app;\n"
    "ALTER ROLE db_owner ADD MEMBER panel_app;\nGO\n"
)
for attempt in range(30):
    result = subprocess.run(["/opt/mssql-tools18/bin/sqlcmd", "-S", "127.0.0.1",
        "-U", "sa", "-C", "-b", "-Q", "SELECT 1"],
        env={**os.environ, "SQLCMDPASSWORD": sa_password}, capture_output=True)
    if result.returncode == 0:
        break
    time.sleep(2)
else:
    raise SystemExit("SQL Server did not become ready; inspect its service log.")
run("/opt/mssql-tools18/bin/sqlcmd", "-S", "127.0.0.1", "-U", "sa", "-C", "-b",
    input=sql, text=True, env={**os.environ, "SQLCMDPASSWORD": sa_password})
run("install", "-d", "-o", "panel-dev", "-g", "panel-dev", "/home/panel-dev/panel-state")
cert = "/home/panel-dev/panel-state/localhost.pfx"
cert_password = secrets.token_hex(24)
run("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "365",
    "-subj", "/CN=localhost", "-addext", "subjectAltName=DNS:localhost,IP:127.0.0.1",
    "-keyout", str(config / "localhost.key"), "-out", str(config / "localhost.crt"),
    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
run("openssl", "pkcs12", "-export", "-out", cert, "-inkey", str(config / "localhost.key"),
    "-in", str(config / "localhost.crt"), "-passout", "env:PANEL_CERT_PASSWORD",
    env={**os.environ, "PANEL_CERT_PASSWORD": cert_password})
run("chown", "panel-dev:panel-dev", cert)
Path(cert).chmod(0o600)
protected(config / "panel.env", "\n".join([
    "ASPNETCORE_ENVIRONMENT=Development",
    "DOTNET_ROOT=/usr/share/dotnet",
    "ASPNETCORE_URLS=https://127.0.0.1:5443",
    f"ASPNETCORE_Kestrel__Certificates__Default__Path={cert}",
    f"ASPNETCORE_Kestrel__Certificates__Default__Password={cert_password}",
    f"ConnectionStrings__DefaultConnection=\"Server=127.0.0.1;Database=vps_deployment_panel;User Id=panel_app;Password={db_password};Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True\"",
    "Database__ApplyMigrationsOnStartup=true",
    "Provisioning__Enabled=false",
    "DataProtection__KeysPath=/home/panel-dev/panel-state/keys",
    "PANEL_CREDENTIAL_ENCRYPTION_KEY=" + base64.b64encode(secrets.token_bytes(32)).decode(),
    "PANEL_BOOTSTRAP_ADMIN_EMAIL=admin@panel.local",
    f"PANEL_BOOTSTRAP_ADMIN_PASSWORD={admin_password}",
]) + "\n")
protected("/home/panel-dev/panel-login.txt",
    f"URL: https://localhost:5443\nEmail: admin@panel.local\nPassword: {admin_password}\n")
run("chown", "panel-dev:panel-dev", "/home/panel-dev/panel-login.txt")
protected("/etc/systemd/system/vps-panel-wsl.service", """[Unit]
Description=VPS Panel local WSL development
After=network.target mssql-server.service
Requires=mssql-server.service

[Service]
User=panel-dev
Group=panel-dev
WorkingDirectory=/home/panel-dev/panel-publish
EnvironmentFile=/etc/vps-panel-wsl/panel.env
ExecStart=/usr/local/bin/dotnet /home/panel-dev/panel-publish/VpsDeploymentPanel.Web.dll
Restart=on-failure
RestartSec=5
UMask=0077

[Install]
WantedBy=multi-user.target
""", 0o644)
run("systemctl", "daemon-reload")
run("systemctl", "enable", "--now", "vps-panel-wsl")
finalize(config, sa_password)
print("Local panel service started. Login details: /home/panel-dev/panel-login.txt")

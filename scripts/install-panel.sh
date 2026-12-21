#!/usr/bin/env bash
# Community change: hide SQL connection input.
set -Eeuo pipefail

APP_NAME='VPS Deployment Panel'
APP_USER='vpspanel'
APP_DIR='/opt/vps-deployment-panel'
ENV_DIR='/etc/vps-deployment-panel'
SERVICE='vps-deployment-panel'
source_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

if [[ $EUID -ne 0 ]]; then echo 'Run with: sudo bash install-panel.sh' >&2; exit 1; fi
if [[ ! -f "$source_dir/VpsDeploymentPanel.Web.dll" ]]; then echo 'Publish output is missing VpsDeploymentPanel.Web.dll.' >&2; exit 1; fi
if [[ ! -s "$source_dir/appsettings.json" ]]; then echo 'Publish output appsettings.json is missing or empty.' >&2; exit 1; fi
if ! command -v apt-get >/dev/null; then echo 'This installer currently supports Debian and Ubuntu.' >&2; exit 1; fi
apt-get update
# docker.io depends on Debian/Ubuntu's containerd package. Hosts with Docker's
# containerd.io already installed cannot install both; leave Docker packages
# untouched and install docker.io only when no engine is already available.
DEBIAN_FRONTEND=noninteractive apt-get install -y nginx openssl curl python3 vsftpd rsync gnupg tar certbot php-fpm
if ! python3 -m json.tool "$source_dir/appsettings.json" >/dev/null 2>&1; then echo 'Publish output appsettings.json is invalid JSON.' >&2; exit 1; fi
if ! command -v docker >/dev/null 2>&1; then
  if dpkg-query -W -f='${Status}' containerd.io 2>/dev/null | grep -q 'install ok installed'; then
    echo 'containerd.io is installed but Docker is missing. Install the matching Docker Engine from your configured Docker repository, then rerun this installer.' >&2
    exit 1
  fi
  DEBIAN_FRONTEND=noninteractive apt-get install -y docker.io
fi
if ! systemctl cat docker.service >/dev/null 2>&1; then
  echo 'A Docker CLI is installed, but its systemd engine service is missing. Install or repair Docker Engine, then rerun this installer.' >&2
  exit 1
fi
if ! command -v dotnet >/dev/null || ! dotnet --list-runtimes | grep -q '^Microsoft.AspNetCore.App 10\.'; then
  if ! DEBIAN_FRONTEND=noninteractive apt-get install -y aspnetcore-runtime-10.0; then
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
    bash /tmp/dotnet-install.sh --channel 10.0 --runtime aspnetcore --install-dir /usr/share/dotnet
    ln -sfn /usr/share/dotnet/dotnet /usr/bin/dotnet
  fi
fi

if [[ ! -f "$ENV_DIR/panel.env" ]]; then
  read -r -s -p 'SQL Server connection string (hidden): ' db_connection; echo
  [[ -n "$db_connection" ]] || { echo 'Connection string is required.' >&2; exit 1; }
  read -r -p 'Initial administrator email: ' admin_email
  [[ "$admin_email" == *@* ]] || { echo 'Enter a valid administrator email.' >&2; exit 1; }
  read -r -s -p 'Initial administrator password (14+ chars, upper/lower/digit/symbol): ' admin_password; echo
  [[ ${#admin_password} -ge 14 && "$admin_password" =~ [A-Z] && "$admin_password" =~ [a-z] && "$admin_password" =~ [0-9] && "$admin_password" =~ [^a-zA-Z0-9] ]] || { echo 'Password does not meet the Identity policy.' >&2; exit 1; }
else
  echo "Existing $ENV_DIR/panel.env found; preserving its secrets and database settings."
fi
read -r -p 'Public IPv4 address for the panel: ' panel_ip
python3 - "$panel_ip" <<'PY'
import ipaddress,sys
try: ipaddress.IPv4Address(sys.argv[1])
except Exception: sys.exit('Enter a valid public IPv4 address.')
PY

mkdir -p "$APP_DIR/app" "$ENV_DIR" /var/lib/vps-deployment-panel/dpkeys
if ! id "$APP_USER" >/dev/null 2>&1; then useradd --system --home /var/lib/vps-deployment-panel --shell /usr/sbin/nologin "$APP_USER"; fi
# Never overwrite assemblies mapped by a running .NET process.
# Upload releases to a separate staging directory before running this installer.
if [[ "$source_dir" == "$(readlink -f "$APP_DIR/app")" ]]; then
  echo 'Run the installer from a separate upload directory, not the live app directory.' >&2
  exit 1
fi
chown -R "$APP_USER":"$APP_USER" /var/lib/vps-deployment-panel

if [[ ! -f "$ENV_DIR/panel.env" ]]; then
  encryption_key="$(openssl rand -base64 32)"
  escape_env() { local v="$1"; v=${v//\\/\\\\}; v=${v//\"/\\\"}; printf '"%s"' "$v"; }
  (
    umask 077
    {
      printf 'ConnectionStrings__DefaultConnection=%s\n' "$(escape_env "$db_connection")"
      printf 'PANEL_BOOTSTRAP_ADMIN_EMAIL=%s\n' "$(escape_env "$admin_email")"
      printf 'PANEL_BOOTSTRAP_ADMIN_PASSWORD=%s\n' "$(escape_env "$admin_password")"
      printf 'PANEL_CREDENTIAL_ENCRYPTION_KEY=%s\n' "$(escape_env "$encryption_key")"
      printf 'PANEL_CREDENTIAL_ENCRYPTION_KEY_ID="env-v1"\nASPNETCORE_ENVIRONMENT="Production"\nASPNETCORE_URLS="http://127.0.0.1:5080"\nAllowedHosts="*"\nDatabase__ApplyMigrationsOnStartup="false"\nProvisioning__Enabled="true"\nProvisioning__HelperPath="/usr/local/sbin/vps-panel-helper"\nDataProtection__KeysPath="/var/lib/vps-deployment-panel/dpkeys"\n'
    } > "$ENV_DIR/panel.env"
  )
  chmod 600 "$ENV_DIR/panel.env"; chown root:root "$ENV_DIR/panel.env"
else
  echo "Existing $ENV_DIR/panel.env found; preserving configured secrets and database settings."
fi

release_dir="$(mktemp -d "$APP_DIR/.release.XXXXXXXX")"
trap 'rm -rf -- "$release_dir"' EXIT
cp -a "$source_dir/." "$release_dir/"
chown -R root:root "$release_dir"
chmod -R go-w "$release_dir"
chmod 0755 "$release_dir"
if systemctl cat "$SERVICE.service" >/dev/null 2>&1; then
  systemctl stop "$SERVICE.service"
fi
echo 'Applying SQL Server migrations from the staged release.'
if ! systemd-run --wait --pipe --collect --unit="$SERVICE-migrate" \
    --property="User=$APP_USER" --property="Group=$APP_USER" \
    --property="EnvironmentFile=$ENV_DIR/panel.env" --property="WorkingDirectory=$release_dir" \
    /usr/bin/dotnet "$release_dir/VpsDeploymentPanel.Web.dll" --migrate-database; then
  echo "Database migration failed. The prior panel files are still in $APP_DIR/app. Correct the database error and rerun the installer before starting the panel." >&2
  exit 1
fi
cp -a "$release_dir/." "$APP_DIR/app/"
chown -R root:root "$APP_DIR/app"
chmod -R go-w "$APP_DIR/app"

# Enable only the local FTP features required by per-project jailed users.
VSFTPD_CONF=/etc/vsftpd.conf
if [[ -f "$VSFTPD_CONF" ]]; then cp -an "$VSFTPD_CONF" "$VSFTPD_CONF.vps-panel-backup"; else touch "$VSFTPD_CONF"; fi
set_ftp_setting() { local key="$1" value="$2"; if grep -qE "^[[:space:]]*${key}=" "$VSFTPD_CONF"; then sed -i "s|^[[:space:]]*${key}=.*|${key}=${value}|" "$VSFTPD_CONF"; else printf '%s=%s\n' "$key" "$value" >> "$VSFTPD_CONF"; fi; }
set_ftp_setting local_enable YES
set_ftp_setting write_enable YES
# Preserve existing users' jail and TLS policy. Panel accounts receive their
# chroot and plain-FTP settings in per-user files created by the helper.
if ! grep -qE '^[[:space:]]*user_config_dir=' "$VSFTPD_CONF"; then
  set_ftp_setting user_config_dir /etc/vsftpd_user_conf
  mkdir -p /etc/vsftpd_user_conf
fi
systemctl enable --now vsftpd
systemctl enable --now docker

if [[ -f "$source_dir/vps-panel-helper" ]]; then
  install -o root -g root -m 0750 "$source_dir/vps-panel-helper" /usr/local/sbin/vps-panel-helper
  sed -i 's/\r$//' /usr/local/sbin/vps-panel-helper
  python3 -m py_compile /usr/local/sbin/vps-panel-helper
  install -d -o root -g root -m 0755 /etc/sudoers.d
  printf '%s ALL=(root) NOPASSWD: /usr/local/sbin/vps-panel-helper\n' "$APP_USER" > /etc/sudoers.d/vps-deployment-panel
  chmod 440 /etc/sudoers.d/vps-deployment-panel
  visudo -cf /etc/sudoers.d/vps-deployment-panel >/dev/null
else echo 'Warning: bundled vps-panel-helper is missing; project provisioning will not work.'; fi

if [[ -f "$source_dir/vps-panel-monitoring-helper" ]]; then
  install -o root -g root -m 0750 "$source_dir/vps-panel-monitoring-helper" /usr/local/sbin/vps-panel-monitoring-helper
  sed -i 's/\r$//' /usr/local/sbin/vps-panel-monitoring-helper
  python3 -m py_compile /usr/local/sbin/vps-panel-monitoring-helper
  printf '%s ALL=(root) NOPASSWD: /usr/local/sbin/vps-panel-monitoring-helper ""\n' "$APP_USER" > /etc/sudoers.d/vps-panel-monitoring
  chmod 440 /etc/sudoers.d/vps-panel-monitoring
  visudo -cf /etc/sudoers.d/vps-panel-monitoring >/dev/null
fi

if [[ -f "$source_dir/vps-panel-snapshot-helper" ]]; then
  install -o root -g root -m 0750 "$source_dir/vps-panel-snapshot-helper" /usr/local/sbin/vps-panel-snapshot-helper
  sed -i 's/\r$//' /usr/local/sbin/vps-panel-snapshot-helper
  python3 -m py_compile /usr/local/sbin/vps-panel-snapshot-helper
  printf '%s ALL=(root) NOPASSWD: /usr/local/sbin/vps-panel-snapshot-helper ""\n' "$APP_USER" > /etc/sudoers.d/vps-panel-snapshots
  chmod 440 /etc/sudoers.d/vps-panel-snapshots
  visudo -cf /etc/sudoers.d/vps-panel-snapshots >/dev/null
  install -d -o root -g root -m 0700 /var/lib/vps-panel-snapshots
fi

cat > "/etc/systemd/system/$SERVICE.service" <<EOF
[Unit]
Description=$APP_NAME
After=network-online.target
Wants=network-online.target
[Service]
Type=simple
User=$APP_USER
Group=$APP_USER
WorkingDirectory=$APP_DIR/app
EnvironmentFile=$ENV_DIR/panel.env
ExecStart=/usr/bin/dotnet $APP_DIR/app/VpsDeploymentPanel.Web.dll
Restart=on-failure
RestartSec=5
StateDirectory=vps-deployment-panel
NoNewPrivileges=false
PrivateTmp=true
# The sudo helper inherits this mount namespace and must update /etc, /srv,
# /usr/local/lib and /var/log. Unix permissions still restrict the panel user.
ProtectSystem=false
ReadWritePaths=/var/lib/vps-deployment-panel
[Install]
WantedBy=multi-user.target
EOF

CERT_DIR='/etc/ssl/vps-deployment-panel'; install -d -m 700 "$CERT_DIR"
openssl req -x509 -nodes -newkey rsa:3072 -days 825 -keyout "$CERT_DIR/panel.key" -out "$CERT_DIR/panel.crt" -subj "/CN=$panel_ip" -addext "subjectAltName=IP:$panel_ip" >/dev/null 2>&1
chmod 600 "$CERT_DIR/panel.key"
panel_site=/etc/nginx/sites-available/vps-deployment-panel
if [[ -f "$panel_site" ]]; then
  panel_site_backup="$(mktemp "${panel_site}.before-install.XXXXXX")"
  cp -p "$panel_site" "$panel_site_backup"
fi
reload_panel_nginx() {
  nginx -t && systemctl reload nginx
}
restore_panel_nginx() {
  local status=$?
  if (( status != 0 )) && [[ -n ${panel_site_backup:-} ]]; then
    cp -p "$panel_site_backup" "$panel_site"
    reload_panel_nginx || true
  fi
  return "$status"
}
trap restore_panel_nginx EXIT
cat > "$panel_site" <<EOF
server {
    listen 80 default_server;
    listen [::]:80 default_server;
    server_name _;
    location /.well-known/acme-challenge/ {
        root /var/www/certbot;
        default_type text/plain;
        try_files \$uri =404;
    }
    location / { return 421; }
}
server {
    listen 443 ssl default_server;
    listen [::]:443 ssl default_server;
    server_name _;
    ssl_certificate $CERT_DIR/panel.crt;
    ssl_certificate_key $CERT_DIR/panel.key;
    ssl_protocols TLSv1.2 TLSv1.3;
    return 421;
}
server {
    listen 80;
    listen [::]:80;
    server_name $panel_ip;
    location /.well-known/acme-challenge/ {
        root /var/www/certbot;
        default_type text/plain;
        try_files \$uri =404;
    }
    location / { return 301 https://\$host\$request_uri; }
}
server {
    listen 443 ssl;
    listen [::]:443 ssl;
    server_name $panel_ip;
    ssl_certificate $CERT_DIR/panel.crt;
    ssl_certificate_key $CERT_DIR/panel.key;
    ssl_protocols TLSv1.2 TLSv1.3;
    location / {
        client_max_body_size 129m;
        proxy_read_timeout 600s;
        proxy_pass http://127.0.0.1:5080;
        proxy_http_version 1.1;
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto https;
    }
}
EOF
# Nginx includes every file in sites-enabled, regardless of its extension.
# Remove the distro default link and any leftover from earlier installer versions.
for default_site in /etc/nginx/sites-enabled/default /etc/nginx/sites-enabled/default.disabled-by-vps-panel; do
  if [[ -L "$default_site" ]]; then
    rm -f "$default_site"
  elif [[ -f "$default_site" ]]; then
    mv "$default_site" "/etc/nginx/sites-available/$(basename "$default_site").saved-by-vps-panel"
  fi
done
ln -sfn /etc/nginx/sites-available/vps-deployment-panel /etc/nginx/sites-enabled/vps-deployment-panel
install -d -m 0755 /var/www/certbot/.well-known/acme-challenge
systemctl daemon-reload
systemctl enable --now "$SERVICE"
if ! reload_panel_nginx; then exit 1; fi

certbot_bin="$(command -v certbot || true)"
if [[ -x /opt/vps-panel-certbot/bin/certbot ]]; then certbot_bin=/opt/vps-panel-certbot/bin/certbot; fi
read -r -p 'SSL certificate: [s]elf-signed, [d]omain certificate, or [i]p certificate (6-day): ' ssl_mode
case "${ssl_mode,,}" in
  d|domain)
    read -r -p 'Panel DNS name (must resolve to this server): ' ssl_domain
    read -r -p 'Email for certificate expiry notices: ' ssl_email
    ssl_domain="${ssl_domain,,}"
    [[ "$ssl_domain" =~ ^[a-z0-9]([a-z0-9.-]*[a-z0-9])?\.[a-z]{2,63}$ && "$ssl_email" == *@*.* ]] || { echo 'Enter a valid DNS name and email address.' >&2; exit 1; }
    DEBIAN_FRONTEND=noninteractive apt-get install -y certbot
    certbot_bin="${certbot_bin:-/usr/bin/certbot}"
    "$certbot_bin" certonly --non-interactive --agree-tos --email "$ssl_email" --webroot --webroot-path /var/www/certbot --cert-name "$ssl_domain" -d "$ssl_domain"
    panel_cert="/etc/letsencrypt/live/$ssl_domain"
    panel_address="$ssl_domain"
    ;;
  i|ip)
    read -r -p 'Email for certificate expiry notices: ' ssl_email
    [[ "$ssl_email" == *@*.* ]] || { echo 'Enter a valid email address.' >&2; exit 1; }
    certbot_version="$("${certbot_bin:-certbot}" --version 2>/dev/null | awk '{print $2}' || true)"
    if [[ -z "$certbot_version" ]] || ! python3 - "$certbot_version" <<'PY'
import sys
try: version=tuple(int(x) for x in sys.argv[1].split('.')[:2])
except ValueError: sys.exit(1)
sys.exit(0 if version >= (5, 4) else 1)
PY
    then
      echo 'Installing Certbot 5.4+ in /opt/vps-panel-certbot for IP certificate support.'
      DEBIAN_FRONTEND=noninteractive apt-get install -y python3-venv
      python3 -m venv /opt/vps-panel-certbot
      /opt/vps-panel-certbot/bin/python -m pip install --upgrade pip
      /opt/vps-panel-certbot/bin/python -m pip install --upgrade 'certbot>=5.4' certbot-nginx
      certbot_bin=/opt/vps-panel-certbot/bin/certbot
      "$certbot_bin" --version
    fi
    "$certbot_bin" certonly --non-interactive --agree-tos --email "$ssl_email" --preferred-profile shortlived --webroot --webroot-path /var/www/certbot --cert-name vps-panel-ip --ip-address "$panel_ip"
    panel_cert=/etc/letsencrypt/live/vps-panel-ip
    panel_address="$panel_ip"
    ;;
  ''|s|self|self-signed) panel_address="$panel_ip" ;;
  *) echo 'Choose self-signed, domain, or ip.' >&2; exit 1 ;;
esac
if [[ -n ${panel_cert:-} ]]; then
  if [[ ! -s "$panel_cert/fullchain.pem" || ! -s "$panel_cert/privkey.pem" ]]; then
    echo "Certbot did not create the expected certificate files in $panel_cert." >&2
    exit 1
  fi
  sed -i "s|^    ssl_certificate .*|    ssl_certificate $panel_cert/fullchain.pem;|; s|^    ssl_certificate_key .*|    ssl_certificate_key $panel_cert/privkey.pem;|; s|^    server_name [0-9.]*;|    server_name $panel_address;|" "$panel_site"
fi
if [[ "${ssl_mode,,}" == d || "${ssl_mode,,}" == domain || "${ssl_mode,,}" == i || "${ssl_mode,,}" == ip ]]; then
  install -d -m 0755 /etc/letsencrypt/renewal-hooks/deploy
  cat > /etc/letsencrypt/renewal-hooks/deploy/vps-panel-nginx <<'HOOK'
#!/bin/sh
/usr/bin/flock /run/vps-panel-helper.lock /bin/sh -c '/usr/sbin/nginx -t && /bin/systemctl reload nginx'
HOOK
  chmod 0750 /etc/letsencrypt/renewal-hooks/deploy/vps-panel-nginx
  cat > /etc/systemd/system/vps-panel-certbot-renew.service <<EOF
[Unit]
Description=Renew VPS Panel certificates
[Service]
Type=oneshot
ExecStart=$certbot_bin renew --quiet
EOF
  cat > /etc/systemd/system/vps-panel-certbot-renew.timer <<'TIMER'
[Unit]
Description=Check certificate renewal twice daily
[Timer]
OnCalendar=*-*-* 00,12:00:00
RandomizedDelaySec=3600
Persistent=true
[Install]
WantedBy=timers.target
TIMER
  systemctl daemon-reload
  systemctl enable --now vps-panel-certbot-renew.timer
fi
if ! reload_panel_nginx; then exit 1; fi

healthy=false
for _ in $(seq 1 30); do
  if curl -fsS http://127.0.0.1:5080/healthz >/dev/null 2>&1; then healthy=true; break; fi
  sleep 2
done
if [[ "$healthy" != true ]]; then
  echo "Panel did not start. Recent service logs follow:" >&2
  systemctl status --no-pager --full "$SERVICE" >&2 || true
  journalctl -u "$SERVICE" -n 100 --no-pager >&2 || true
  echo "Check SQL connectivity and settings in $ENV_DIR/panel.env, then run: systemctl restart $SERVICE" >&2
  exit 1
fi
# Remove the bootstrap password once the account has been created successfully.
sed -i '/^PANEL_BOOTSTRAP_ADMIN_EMAIL=/d;/^PANEL_BOOTSTRAP_ADMIN_PASSWORD=/d' "$ENV_DIR/panel.env"
trap - EXIT
systemctl restart "$SERVICE"
printf '\n%s installed. Open https://%s\n' "$APP_NAME" "${panel_address:-$panel_ip}"
printf 'If a firewall is active, allow TCP ports 80 and 443. Environment settings: %s\n' "$ENV_DIR/panel.env"

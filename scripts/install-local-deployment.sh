#!/usr/bin/env bash
# Installs loopback-only deployment dependencies for the documented WSL setup.
set -Eeuo pipefail
[[ $(id -u) == 0 ]] || { echo 'Run as root inside WSL.'; exit 1; }
grep -qi microsoft /proc/sys/kernel/osrelease || { echo 'This installer is for local WSL testing only.'; exit 1; }
source_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
if [[ -x /usr/sbin/nginx && ! -f /etc/vps-panel-wsl/deployment-local.ready ]]; then
    echo 'Existing Nginx installation needs manual review; no configuration was changed.'
    exit 1
fi
id panel-dev >/dev/null
id vpspanel >/dev/null
DEBIAN_FRONTEND=noninteractive apt-get update -qq
DEBIAN_FRONTEND=noninteractive apt-get install -y nginx vsftpd rsync
systemctl stop nginx vsftpd
if [[ -L /etc/nginx/sites-enabled/default ]]; then
    [[ $(readlink -f /etc/nginx/sites-enabled/default) == /etc/nginx/sites-available/default ]] || exit 1
    unlink /etc/nginx/sites-enabled/default
fi
cat > /etc/nginx/sites-available/vps-panel-local-default <<'NGINX'
server {
    listen 127.0.0.1:80 default_server;
    server_name _;
    return 404;
}
NGINX
ln -sf /etc/nginx/sites-available/vps-panel-local-default /etc/nginx/sites-enabled/vps-panel-local-default
cat > /etc/vsftpd.conf <<'FTP'
listen=YES
listen_ipv6=NO
listen_address=127.0.0.1
anonymous_enable=NO
local_enable=YES
write_enable=YES
local_umask=022
dirmessage_enable=YES
use_localtime=YES
xferlog_enable=YES
connect_from_port_20=YES
secure_chroot_dir=/var/run/vsftpd/empty
pam_service_name=vsftpd
user_config_dir=/etc/vsftpd_user_conf
FTP
install -d -o root -g root -m 0755 /etc/vsftpd_user_conf /var/run/vsftpd/empty /var/lib/vps-panel
install -d -o root -g vpspanel -m 0770 /var/lib/vps-panel/artifacts
install -o root -g root -m 0750 "$source_dir/vps-panel-helper" /usr/local/sbin/vps-panel-helper
sed -i 's/\r$//' /usr/local/sbin/vps-panel-helper
python3 -m py_compile /usr/local/sbin/vps-panel-helper
printf '%s\n' 'panel-dev ALL=(root) NOPASSWD: /usr/local/sbin/vps-panel-helper' > /etc/sudoers.d/vps-panel-wsl-helper
chown root:root /etc/sudoers.d/vps-panel-wsl-helper
chmod 0440 /etc/sudoers.d/vps-panel-wsl-helper
visudo -cf /etc/sudoers.d/vps-panel-wsl-helper
usermod -a -G vpspanel panel-dev
if [[ ! -e /usr/bin/dotnet && -x /usr/share/dotnet/dotnet ]]; then ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet; fi
python3 - <<'PY'
from pathlib import Path
import os
import tempfile
path = Path('/etc/vps-panel-wsl/panel.env')
keys = {'Deployment__Enabled': 'true', 'Deployment__LocalOnly': 'true'}
lines = [line for line in path.read_text().splitlines() if line.split('=', 1)[0] not in keys]
lines.extend(f'{key}={value}' for key, value in keys.items())
with tempfile.NamedTemporaryFile(mode='w', dir=path.parent, delete=False) as target:
    target.write('\n'.join(lines) + '\n')
    name = target.name
os.chmod(name, 0o600)
os.replace(name, path)
PY
/usr/sbin/nginx -t
systemctl enable --now nginx vsftpd
touch /etc/vps-panel-wsl/deployment-local.ready
echo 'Local deployment dependencies ready. Listeners are loopback-only; bulk provisioning remains unchanged.'

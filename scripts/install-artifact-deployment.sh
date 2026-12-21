#!/usr/bin/env bash
# Update an existing Debian/Ubuntu panel with outbound artifact deployment.
set -Eeuo pipefail
[[ $(id -u) == 0 ]] || { echo 'Run as root on the existing panel VPS.'; exit 1; }
panel_service_user="${PANEL_SERVICE_USER:-vpspanel}"
[[ "$panel_service_user" =~ ^[a-z_][a-z0-9_-]*$ ]] || exit 1
id "$panel_service_user" >/dev/null
[[ -f /etc/vps-deployment-panel/panel.env ]] || { echo 'Existing panel configuration was not found.'; exit 1; }
for executable in /usr/sbin/nginx /usr/sbin/vsftpd /usr/bin/rsync /usr/bin/sudo; do
    [[ -x "$executable" ]] || { echo "Missing prerequisite: $executable"; exit 1; }
done
source_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
python3 - "$source_dir/vps-panel-helper" <<'PY'
from pathlib import Path
import sys
compile(Path(sys.argv[1]).read_text(encoding='utf-8-sig'), 'vps-panel-helper', 'exec')
PY
install -o root -g root -m 0750 "$source_dir/vps-panel-helper" /usr/local/sbin/vps-panel-helper
sed -i 's/\r$//' /usr/local/sbin/vps-panel-helper
install -d -o root -g root -m 0755 /var/lib/vps-panel
install -d -o root -g "$(id -gn "$panel_service_user")" -m 0770 /var/lib/vps-panel/artifacts
install -d -o root -g root -m 0711 /var/lib/vps-panel/builds
install -d -o root -g "$(id -gn "$panel_service_user")" -m 0750 /var/log/vps-panel-builds
sudo -n -u "$panel_service_user" sudo -n -l /usr/local/sbin/vps-panel-helper >/dev/null || {
    echo 'The existing restricted helper sudo rule must allow this panel account before enabling deployment.'
    exit 1
}
python3 - <<'PY'
from pathlib import Path
import os
import tempfile
path = Path('/etc/vps-deployment-panel/panel.env')
settings = {'Deployment__Enabled': 'true', 'Deployment__LocalOnly': 'false'}
lines = [line for line in path.read_text().splitlines() if line.split('=', 1)[0] not in settings]
lines.extend(f'{key}={value}' for key, value in settings.items())
with tempfile.NamedTemporaryFile(mode='w', dir=path.parent, delete=False) as target:
    target.write('\n'.join(lines) + '\n')
    name = target.name
os.chmod(name, 0o600)
os.replace(name, path)
PY
echo 'Artifact deployment configured. Start/restart the panel only after installing the complete new publish output.'

#!/usr/bin/env bash
set -euo pipefail

[[ $EUID -eq 0 ]] || { echo 'Run this script as root on the panel VPS.' >&2; exit 1; }
site=/etc/nginx/sites-available/vps-deployment-panel
cert=/etc/letsencrypt/live/vps-panel-ip
test -s "$cert/fullchain.pem"
test -s "$cert/privkey.pem"
test -f "$site"
backup="$(mktemp "${site}.before-ip-cert.XXXXXX")"
cp -a "$site" "$backup"
python3 - "$site" "$cert" <<'PY'
from pathlib import Path
import ipaddress
import re
import sys
path = Path(sys.argv[1])
cert = Path(sys.argv[2])
content = path.read_text(encoding='utf-8')
for configured in re.findall(r'(?m)^\s*ssl_certificate\s+(\S+);', content):
    old = Path(configured).parent
    if old == cert:
        continue
    try:
        if old.parent != cert.parent:
            raise ValueError()
        ipaddress.IPv4Address(old.name)
    except ValueError:
        raise SystemExit('The panel is not configured with an existing Let\'s Encrypt IP certificate.')
content, chains = re.subn(r'(?m)^(\s*ssl_certificate\s+)\S+;', rf'\g<1>{cert}/fullchain.pem;', content)
content, keys = re.subn(r'(?m)^(\s*ssl_certificate_key\s+)\S+;', rf'\g<1>{cert}/privkey.pem;', content)
if chains not in (1, 2) or keys != chains:
    raise SystemExit('Could not identify the panel certificate directives.')
path.write_text(content, encoding='utf-8')
PY
if ! (nginx -t && systemctl reload nginx); then
    cp -a "$backup" "$site"
    nginx -t && systemctl reload nginx || true
    exit 1
fi
printf 'backup=%s\n' "$backup"

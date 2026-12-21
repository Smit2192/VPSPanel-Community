"""Opt-in WSL integration runner. Never run on a production panel.

As WSL root: PANEL_DEPLOYMENT_SMOKE=1 python3 tests/run_local_deployment_smoke.py
Temporarily stops only vps-panel-wsl; restores its running state in finally.
"""
from pathlib import Path
import os
import re
import shlex
import subprocess

if os.environ.get('PANEL_DEPLOYMENT_SMOKE') != '1' or os.geteuid() != 0:
    raise SystemExit('Explicit opt-in and local WSL root are required.')
if 'microsoft' not in Path('/proc/sys/kernel/osrelease').read_text().lower():
    raise SystemExit('This runner is restricted to local WSL.')

environment = dict(os.environ)
environment.pop('XDG_RUNTIME_DIR', None)
environment['DOTNET_CLI_HOME'] = '/home/panel-dev'
for line in Path('/etc/vps-panel-wsl/panel.env').read_text().splitlines():
    if not line.strip() or line.startswith('#'):
        continue
    key, value = line.split('=', 1)
    environment[key] = shlex.split(value)[0] if value else ''
if environment.get('Deployment__LocalOnly') != 'true':
    raise SystemExit('Local-only deployment configuration is required.')

os.umask(0o077)
was_running = subprocess.run(['systemctl', 'is-active', '--quiet', 'vps-panel-wsl']).returncode == 0
subprocess.run(['systemctl', 'stop', 'vps-panel-wsl'], check=True)
try:
    result = subprocess.run(['runuser', '-u', 'panel-dev', '--', 'dotnet', 'run', '--project',
        str(Path(__file__).resolve().parent / 'VpsDeploymentPanel.IntegrationSmoke')],
        env=environment, capture_output=True, text=True)
    for line in result.stdout.splitlines():
        if line.startswith('TEST_ARCHIVE='):
            name = line.split('=', 1)[1]
            if re.fullmatch(r'[a-f0-9-]{36}\.zip', name):
                (Path('/srv/vps-panel/archives') / name).unlink(missing_ok=True)
        else:
            print(line)
    if result.returncode:
        print(result.stderr)
    raise SystemExit(result.returncode)
finally:
    if was_running:
        subprocess.run(['systemctl', 'start', 'vps-panel-wsl'], check=True)

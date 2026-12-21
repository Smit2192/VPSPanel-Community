"""Exercise Node and rootless container build output through the staged helper."""
import json
import os
import pwd
import subprocess
import sys
import tempfile
import uuid
import zipfile
from pathlib import Path

helper = Path(sys.argv[1])
artifact_root = Path('/var/lib/vps-panel/artifacts')
owner = pwd.getpwnam('vpspanel')


def check(technology, files, output, expected, project_file=None):
    deployment = uuid.uuid4()
    source = artifact_root / (deployment.hex + '.source.zip')
    artifact = artifact_root / (deployment.hex + '.zip')
    try:
        with zipfile.ZipFile(source, 'x') as archive:
            for name, content in files.items():
                archive.writestr('repo/' + name, content)
        os.chown(source, owner.pw_uid, owner.pw_gid)
        component = {
            'technology': technology, 'sourceDirectory': '.', 'outputDirectory': output,
            'deploymentDestination': '.', 'projectFile': project_file or ('Dockerfile' if technology == 'Docker' else None),
            'packageManager': 'npm' if technology == 'Node' else None,
            'packageManagerVersion': None, 'dockerBuildArguments': None, 'nodePackages': [],
        }
        request = {
            'operation': 'buildServerArtifact', 'requestId': str(uuid.uuid4()),
            'projectId': str(uuid.uuid4()), 'projectKey': 'smoke',
            'deploymentId': str(deployment), 'commitSha': 'a' * 40,
            'maxArtifactMiB': 64, 'components': [component],
        }
        environment = dict(os.environ, SUDO_UID=str(owner.pw_uid))
        result = subprocess.run([sys.executable, str(helper)], input=json.dumps(request), text=True,
                                capture_output=True, env=environment, check=False, timeout=180)
        assert result.returncode == 0, result.stderr
        payload = json.loads(result.stdout)
        assert payload['succeeded'], payload
        with zipfile.ZipFile(artifact) as archive:
            assert expected in archive.namelist(), archive.namelist()
        assert artifact.stat().st_uid == owner.pw_uid
        print(technology + ' server build smoke passed')
    finally:
        source.unlink(missing_ok=True)
        artifact.unlink(missing_ok=True)


package_json = json.dumps({'name': 'server-build-smoke', 'version': '1.0.0',
    'scripts': {'build': 'node -e "require(\'fs\').mkdirSync(\'dist\');require(\'fs\').writeFileSync(\'dist/index.html\',\'ok\')"'}})
with tempfile.TemporaryDirectory() as directory:
    folder = Path(directory)
    (folder / 'package.json').write_text(package_json)
    subprocess.run(['npm', 'install', '--package-lock-only', '--ignore-scripts', '--no-audit', '--no-fund'],
                   cwd=folder, check=True, stdout=subprocess.DEVNULL)
    package_lock = (folder / 'package-lock.json').read_text()
check('Node', {'package.json': package_json, 'package-lock.json': package_lock}, 'dist', 'index.html')

check('Docker', {'Dockerfile': 'FROM scratch\nCOPY index.html /index.html\n',
                 'index.html': 'container smoke'}, '.', 'vps-docker-image.tar')

check('Php', {'index.php': '<?php echo "ok"; ?>'}, '.', 'index.php')

check('AspNetCore', {
    'Smoke.csproj': '<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>',
    'Program.cs': 'using Microsoft.AspNetCore.Builder; var app = WebApplication.Create(args); app.MapGet("/", () => "ok"); app.Run();',
}, 'out', 'Smoke.dll', 'Smoke.csproj')

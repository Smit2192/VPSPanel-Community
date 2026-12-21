"""Run a harmless static build through the staged VPS helper, then remove fixtures."""
import json
import os
import pwd
import subprocess
import sys
import uuid
import zipfile
from pathlib import Path

helper = Path(sys.argv[1])
deployment = uuid.uuid4()
artifact_root = Path('/var/lib/vps-panel/artifacts')
source = artifact_root / (deployment.hex + '.source.zip')
artifact = artifact_root / (deployment.hex + '.zip')
request = {
    'operation': 'buildServerArtifact',
    'requestId': str(uuid.uuid4()),
    'projectId': str(uuid.uuid4()),
    'projectKey': 'smoke',
    'deploymentId': str(deployment),
    'commitSha': 'a' * 40,
    'maxArtifactMiB': 16,
    'components': [{
        'technology': 'Static', 'sourceDirectory': '.', 'outputDirectory': '.',
        'deploymentDestination': '.', 'projectFile': None,
        'packageManager': None, 'packageManagerVersion': None,
        'dockerBuildArguments': None, 'nodePackages': [],
    }],
}
try:
    with zipfile.ZipFile(source, 'x') as archive:
        archive.writestr('repo/index.html', '<h1>server build smoke</h1>')
    os.chown(source, pwd.getpwnam('vpspanel').pw_uid, pwd.getpwnam('vpspanel').pw_gid)
    environment = dict(os.environ, SUDO_UID=str(pwd.getpwnam('vpspanel').pw_uid))
    result = subprocess.run([sys.executable, str(helper)], input=json.dumps(request), text=True,
                            capture_output=True, env=environment, check=False)
    assert result.returncode == 0, result.stderr
    payload = json.loads(result.stdout)
    assert payload['succeeded'], payload
    with zipfile.ZipFile(artifact) as archive:
        assert archive.read('index.html') == b'<h1>server build smoke</h1>'
    assert artifact.stat().st_uid == pwd.getpwnam('vpspanel').pw_uid
    print('server build smoke passed')
finally:
    source.unlink(missing_ok=True)
    artifact.unlink(missing_ok=True)

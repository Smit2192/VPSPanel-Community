"""Build the tracked marketing Next.js source with rootless Podman, without activating it."""
import json
import os
import pwd
import shutil
import subprocess
import sys
import uuid
import zipfile
from pathlib import Path

helper = Path(sys.argv[1])
original = Path(sys.argv[2])
deployment = uuid.uuid4()
root = Path('/var/lib/vps-panel/artifacts')
source = root / (deployment.hex + '.source.zip')
artifact = root / (deployment.hex + '.zip')
owner = pwd.getpwnam('vpspanel')
sha = 'b' * 40
try:
    with zipfile.ZipFile(original) as archive:
        assert not any(name.endswith('/.env') for name in archive.namelist())
    shutil.copyfile(original, source)
    os.chown(source, owner.pw_uid, owner.pw_gid)
    request = {
        'operation': 'buildServerArtifact', 'requestId': str(uuid.uuid4()),
        'projectId': str(uuid.uuid4()), 'projectKey': 'smoke',
        'deploymentId': str(deployment), 'commitSha': sha,
        'maxArtifactMiB': 2000, 'strategy': 'Together',
        'components': [{
            'technology': 'NextJs', 'sourceDirectory': '.', 'outputDirectory': '.',
            'deploymentDestination': '.', 'projectFile': None, 'packageManager': 'npm',
            'packageManagerVersion': None, 'dockerBuildArguments': None, 'nodePackages': [],
        }],
    }
    environment = dict(os.environ, SUDO_UID=str(owner.pw_uid))
    result = subprocess.run([sys.executable, str(helper)], input=json.dumps(request), text=True,
                            capture_output=True, env=environment, check=False, timeout=900)
    assert result.returncode == 0, result.stderr
    payload = json.loads(result.stdout)
    assert payload['succeeded'], payload
    with zipfile.ZipFile(artifact) as archive:
        assert 'vps-docker-image.tar' in archive.namelist()
        assert 'vps-docker-image.env' in archive.namelist()
    print('Next.js server build smoke passed')
finally:
    source.unlink(missing_ok=True)
    artifact.unlink(missing_ok=True)

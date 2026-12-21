import importlib.machinery
import importlib.util
import io
import os
from pathlib import Path, PurePosixPath
import sys
from types import ModuleType
import stat
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from unittest.mock import patch


source = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-helper'
loader = importlib.machinery.SourceFileLoader('artifact_helper_under_test', str(source))
spec = importlib.util.spec_from_loader(loader.name, loader)
helper = importlib.util.module_from_spec(spec)
linux_modules = {name: ModuleType(name) for name in ('fcntl', 'grp', 'pwd')} if os.name == 'nt' else {}
with patch.dict(sys.modules, linux_modules):
    loader.exec_module(helper)


class ArtifactExtractionTests(unittest.TestCase):
    def test_rollback_rejects_invalid_commit_before_touching_project_files(self):
        request = {'operation': 'rollbackProject', 'projectId': '11111111-1111-1111-1111-111111111111',
            'projectKey': 'test', 'domain': 'example.com', 'ftpUsername': 'ftp_test_11111111', 'commitSha': '../bad'}
        with self.assertRaises(helper.SafeProvisioningError):
            helper.rollback_project(request)

    def test_disk_usage_rejects_untrusted_project_identity(self):
        with self.assertRaises(helper.SafeProvisioningError):
            helper.project_disk_usage({'operation': 'projectDiskUsage', 'projectKey': '../bad',
                'projectId': '11111111-1111-1111-1111-111111111111', 'domain': 'example.com'})

    @unittest.skipIf(os.name == 'nt', 'Requires Linux file ownership and locking.')
    def test_rollback_switches_only_to_a_retained_release(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            apps, sites, systemd, states, locks = [root / name for name in ('apps', 'sites', 'systemd', 'states', 'locks')]
            for path in (apps, sites, systemd, states, locks): path.mkdir()
            project = apps / 'test'
            releases = project / 'releases'
            releases.mkdir(parents=True)
            old, target = releases / ('a' * 40), releases / ('b' * 40)
            old.mkdir(); target.mkdir()
            (project / 'current').symlink_to(old)
            project_id = '11111111-1111-1111-1111-111111111111'
            (sites / 'vps-panel-test.conf').write_text('# Managed by VPS Panel: ' + project_id + '\n')
            request = {'operation': 'rollbackProject', 'projectId': project_id, 'projectKey': 'test',
                'domain': 'example.com', 'ftpUsername': 'ftp_test_11111111', 'commitSha': 'b' * 40}
            with patch.multiple(helper, APP_ROOT=apps, NGINX_AVAILABLE=sites, SYSTEMD=systemd, DEPLOY_STATE=states, LOCK_ROOT=locks):
                result = helper.rollback_project(request)
            self.assertTrue(result['succeeded'])
            self.assertEqual((project / 'current').resolve(), target)
            self.assertEqual((states / 'test.sha').read_text().strip(), 'b' * 40)

    @unittest.skipIf(os.name == 'nt' or not hasattr(os, 'geteuid') or os.geteuid() != 0, 'Requires root-owned Linux fixtures.')
    def test_component_rollback_preserves_sibling_release_and_service(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            project = root / 'test'
            sites, systemd, locks = [root / name for name in ('sites', 'systemd', 'locks')]
            for path in (sites, systemd, locks):
                path.mkdir()
            project_id = '11111111-1111-1111-1111-111111111111'
            selected_id = '22222222-2222-2222-2222-222222222222'
            sibling_id = '33333333-3333-3333-3333-333333333333'
            selected, sibling = [project / 'components' / component for component in (selected_id, sibling_id)]
            for index, scope in enumerate((selected, sibling), 1):
                active = scope / 'releases' / ('a' * 40)
                active.mkdir(parents=True)
                (scope / 'current').symlink_to(active)
                service = f'vps-panel-test-{index}.service'
                (scope / 'service').write_text(service + '\n')
                (systemd / service).write_text(f'active unit {index}')
            target = selected / 'releases' / ('b' * 40)
            target.mkdir()
            (target / '.panel-service').write_text('previous unit 1')
            (sites / 'vps-panel-test.conf').write_text('# Managed by VPS Panel: ' + project_id + '\n')
            request = {'operation': 'rollbackProject', 'projectId': project_id, 'projectKey': 'test', 'domain': 'example.com',
                       'ftpUsername': 'ftp_test_11111111', 'commitSha': 'b' * 40, 'componentId': selected_id}

            with patch.multiple(helper, APP_ROOT=root, NGINX_AVAILABLE=sites, SYSTEMD=systemd, LOCK_ROOT=locks), patch.object(helper, 'run') as run:
                result = helper.rollback_project(request)

            self.assertTrue(result['succeeded'])
            self.assertEqual((selected / 'current').resolve(), target)
            self.assertEqual((sibling / 'current').resolve(), sibling / 'releases' / ('a' * 40))
            self.assertEqual([call.args[0][-1] for call in run.call_args_list], ['daemon-reload', 'vps-panel-test-1.service', 'vps-panel-test-1.service'])
            self.assertEqual((systemd / 'vps-panel-test-1.service').read_text(), 'previous unit 1')
            self.assertEqual((systemd / 'vps-panel-test-2.service').read_text(), 'active unit 2')

    @unittest.skipIf(os.name == 'nt' or not hasattr(os, 'geteuid') or os.geteuid() != 0 or not shutil.which('rsync'),
                     'Requires root-owned Linux fixtures and rsync.')
    def test_component_worker_activates_only_the_requested_artifact(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            project = root / 'app'
            selected_id = '22222222-2222-2222-2222-222222222222'
            sibling_id = '33333333-3333-3333-3333-333333333333'
            components = [
                {'componentId': selected_id, 'technology': 'React', 'deploymentDestination': 'web'},
                {'componentId': sibling_id, 'technology': 'Static', 'deploymentDestination': 'docs'},
            ]
            selected, sibling = [project / 'components' / component for component in (selected_id, sibling_id)]
            legacy = project / 'releases' / ('a' * 40)
            for destination in ('web', 'docs'):
                page = legacy / destination / 'index.html'
                page.parent.mkdir(parents=True)
                page.write_text(destination)
            (project / 'current').symlink_to(legacy)
            with patch.multiple(helper, APP_ROOT=root, LIB=root / 'lib', SYSTEMD=root / 'units'):
                helper.prepare_component_releases(project, components, helper.grp.getgrnam('www-data').gr_gid)
                _, worker, _, _, _ = helper.deployment_artifacts({}, 'app', selected_id, root / 'ftp', 'www-data', components)
            incoming = selected / 'artifact-incoming'
            (incoming / 'app' / 'web').mkdir(parents=True)
            (incoming / 'app' / 'web' / 'index.html').write_text('new frontend')
            (incoming / 'deploy-id.txt').write_text('b' * 40)
            script = root / 'deploy.py'
            script.write_text(worker.replace("Path('/run/lock/vps-panel-'", "Path(" + repr(str(root / 'lock-'))))

            subprocess.run([sys.executable, str(script), '--panel-artifact', selected_id], check=True)

            self.assertEqual((selected / 'current' / 'web' / 'index.html').read_text(), 'new frontend')
            self.assertEqual((sibling / 'current' / 'docs' / 'index.html').read_text(), 'docs')
            self.assertEqual((sibling / 'current').resolve().name, 'a' * 40)
            self.assertEqual((project / 'current').resolve(), legacy)

    def archive(self, entries):
        stream = io.BytesIO()
        with zipfile.ZipFile(stream, 'w') as archive:
            for name, content in entries:
                if isinstance(name, str):
                    entry = zipfile.ZipInfo(name)
                    entry.filename = name
                    name = entry
                archive.writestr(name, content)
        stream.seek(0)
        return stream

    def test_extracts_nested_regular_files_and_hidden_assets(self):
        with tempfile.TemporaryDirectory() as directory:
            helper.extract_deployment_archive(self.archive([('index.html', '<h1>Hello</h1>'),
                ('assets/site.css', 'body{}'), ('.well-known/probe.txt', 'ok')]), Path(directory))
            self.assertEqual((Path(directory) / 'assets/site.css').read_text(), 'body{}')
            self.assertEqual((Path(directory) / '.well-known/probe.txt').read_text(), 'ok')

    @unittest.skipIf(os.name == 'nt' or not hasattr(os, 'geteuid') or os.geteuid() != 0,
                     'Requires root-owned Linux fixtures and sparse files.')
    def test_regular_deployment_accepts_a_2000_mib_artifact_and_rejects_one_more_byte(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            apps, sites, artifacts, states, library = [root / name for name in ('apps', 'sites', 'artifacts', 'state', 'lib')]
            for path in (apps, sites, artifacts, states, library):
                path.mkdir()
            project_id = '11111111-1111-1111-1111-111111111111'
            run_id = '22222222-2222-2222-2222-222222222222'
            commit = 'a' * 40
            project = apps / 'test'
            release = project / 'releases' / commit
            release.mkdir(parents=True)
            (project / 'current').symlink_to(release)
            (states / 'test.sha').write_text(commit, encoding='ascii')
            (sites / 'vps-panel-test.conf').write_text(f'# Managed by VPS Panel: {project_id}\n', encoding='utf-8')
            (library / 'deploy').mkdir()
            (library / 'deploy' / 'test.py').touch()
            artifact = artifacts / (run_id.replace('-', '') + '.zip')
            limit = 2000 * 1024 * 1024
            data = self.archive([('index.html', 'Ready')]).getvalue()
            request = {'projectKey': 'test', 'projectId': project_id, 'ftpUsername': 'ftp_test_11111111',
                       'domain': 'example.com', 'deploymentId': run_id, 'commitSha': commit}

            with (patch.multiple(helper, ARTIFACT_ROOT=artifacts, NGINX_AVAILABLE=sites, APP_ROOT=apps, DEPLOY_STATE=states, LIB=library),
                  patch.dict(os.environ, {'SUDO_UID': '0'}), patch.object(helper, 'run', return_value=subprocess.CompletedProcess([], 0)),
                  patch.object(helper, 'extract_deployment_archive', wraps=helper.extract_deployment_archive) as extract):
                with artifact.open('wb') as output:
                    output.seek(limit - len(data))
                    output.write(data)
                self.assertTrue(helper.deploy_artifact(request)['succeeded'])
                self.assertEqual('Ready', (project / 'artifact-incoming' / 'app' / 'index.html').read_text())
                self.assertEqual({'limit': 2 * limit, 'file_limit': 2 * limit}, extract.call_args.kwargs)

                with artifact.open('wb') as output:
                    output.truncate(limit + 1)
                with self.assertRaises(helper.SafeProvisioningError) as error:
                    helper.deploy_artifact(request)
                self.assertEqual('unsafe-artifact-owner', error.exception.code)

    def test_rejects_paths_that_escape_or_use_platform_specific_separators(self):
        for name in ['../escape', '/etc/passwd', 'site/../../escape', 'C:/escape', 'site\\escape', 'site//file']:
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                with self.assertRaises(helper.SafeProvisioningError):
                    helper.extract_deployment_archive(self.archive([(name, 'bad')]), Path(directory))
                self.assertEqual(list(Path(directory).iterdir()), [])

    def test_docker_upstream_waits_for_an_http_response(self):
        worker = helper.deploy_worker_source('/tmp/ftp', '/tmp/app', 'test', 'test', 'www-data', [], [], 5, [])
        namespace = {}
        exec(worker.partition('\nC = json.loads(')[0], namespace)
        with patch('http.client.HTTPConnection') as connect, patch('time.sleep') as sleep:
            connection = connect.return_value
            connection.getresponse.side_effect = [ConnectionRefusedError(), connection.getresponse.return_value]
            namespace['verify_docker_upstream'](3481)
        self.assertEqual(2, connect.call_count)
        connect.assert_called_with('127.0.0.1', 3481, timeout=2)
        sleep.assert_called_once_with(1)

        with patch('time.monotonic', side_effect=[0, 46]):
            with self.assertRaises(namespace['DockerUpstreamUnavailable']):
                namespace['verify_docker_upstream'](3481)

    def test_rejects_symlink_and_duplicate_entries_before_extraction(self):
        link = zipfile.ZipInfo('link')
        link.create_system = 3
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(helper.SafeProvisioningError):
                helper.extract_deployment_archive(self.archive([(link, '/etc')]), Path(directory))
            self.assertEqual(list(Path(directory).iterdir()), [])
        with tempfile.TemporaryDirectory() as directory:
            with self.assertWarns(UserWarning):
                duplicate = self.archive([('file', 'first'), ('file', 'second')])
            with self.assertRaises(helper.SafeProvisioningError):
                helper.extract_deployment_archive(duplicate, Path(directory))
            self.assertEqual(list(Path(directory).iterdir()), [])

    def test_rejects_empty_artifact(self):
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(helper.SafeProvisioningError):
                helper.extract_deployment_archive(self.archive([]), Path(directory))

    def test_local_nginx_preview_is_loopback_only_and_keeps_managed_identity(self):
        request = {'projectId': 'a' * 36, 'domain': 'example.test', 'localOnly': True}
        component = {'technology': 'Static', 'deploymentDestination': 'app', 'route': '/'}
        domains = [{'hostName': request['domain'], 'isPrimary': True, 'sslEnabled': True,
                    'redirectToPrimary': False, 'redirectHttpToHttps': True}]
        config = helper.render_domain_sites(request, 'test-app', PurePosixPath('/srv/vps-panel/apps/test-app'),
                                            [component], domains, {})
        self.assertIn('listen 127.0.0.1:80;', config)
        self.assertIn('test-app.localhost', config)
        self.assertNotIn('listen 80;', config)
        self.assertIn('root /srv/vps-panel/apps/test-app/current;', config)
        self.assertNotIn('/current/app', config)

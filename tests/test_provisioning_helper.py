"""Unprivileged regression tests for the Linux helper; no server commands run."""
import ast
import builtins
from contextlib import nullcontext, redirect_stderr
from io import StringIO
from pathlib import Path
import json
import re
import stat
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

HELPER = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-helper'


class FtpSetupTests(unittest.TestCase):
    def test_password_is_passed_to_chpasswd_via_stdin(self):
        tree = ast.parse(HELPER.read_text(encoding='utf-8-sig'))
        function = next(node for node in tree.body if isinstance(node, ast.FunctionDef) and node.name == 'ensure_vsftpd')
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            conf = root / 'vsftpd.conf'
            conf.write_text('local_enable=YES\nwrite_enable=YES\n', encoding='utf-8')
            home = root / 'ftp-user'
            account = SimpleNamespace(pw_dir=str(home), pw_uid=1234, pw_gid=1234)
            run = Mock()
            scope = dict(Path=Path, VSFTPD_CONF=conf, VSFTPD_USER_CONF=root / 'users',
                         shutil=SimpleNamespace(which=lambda _: '/usr/sbin/vsftpd'),
                         os=SimpleNamespace(chown=Mock(), chmod=Mock()),
                         pwd=SimpleNamespace(getpwnam=lambda _: account),
                         atomic_write=Mock(), run=run, SafeProvisioningError=RuntimeError)
            exec(compile(ast.Module(body=[function], type_ignores=[]), str(HELPER), 'exec'), scope)
            result = scope['ensure_vsftpd']('ftp_test_12345678', home, 'test-only-password')
            self.assertEqual(home, result)
            scope['os'].chown.assert_any_call(home, account.pw_uid, account.pw_gid)
            scope['os'].chmod.assert_any_call(home, 0o750)
            self.assertNotIn(unittest.mock.call(home, 0, 0), scope['os'].chown.call_args_list)
            per_user = next(call.args[1] for call in scope['atomic_write'].call_args_list if call.args[0] == root / 'users' / 'ftp_test_12345678')
            self.assertIn('chroot_local_user=YES', per_user)
            self.assertIn('allow_writeable_chroot=YES', per_user)
            self.assertIn('force_local_logins_ssl=NO', per_user)
            run.assert_any_call(['/usr/sbin/chpasswd'], input_text='ftp_test_12345678:test-only-password\n')
            for call in run.call_args_list:
                self.assertNotIn('test-only-password', ' '.join(call.args[0]))

    def test_provision_passes_validated_password_to_ftp_setup(self):
        tree = ast.parse(HELPER.read_text(encoding='utf-8-sig'))
        provision = next(node for node in tree.body if isinstance(node, ast.FunctionDef) and node.name == 'provision')
        calls = [node for node in ast.walk(provision) if isinstance(node, ast.Call)
                 and isinstance(node.func, ast.Name) and node.func.id == 'ensure_vsftpd']
        self.assertEqual(1, len(calls))
        self.assertEqual(['ftp_username', 'ftp_home', 'ftp_password'], [arg.id for arg in calls[0].args])


class DeploymentArtifactTests(unittest.TestCase):
    project_id = '5588a084-a19d-4cfb-9116-15ddc53368cc'

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.run = Mock()
        self.scope = dict(Path=Path, json=json, re=re, stat=stat, run=self.run, atomic_write=self.write,
                          APP_ROOT=self.root / 'apps', LIB=self.root / 'lib', DEPLOY_STATE=self.root / 'state',
                          SYSTEMD=self.root / 'units', SafeProvisioningError=RuntimeError)
        names = {'deploy_worker_source', 'deployment_artifacts', 'workflow_file', 'replace_deployment_artifacts'}
        tree = ast.parse(HELPER.read_text(encoding='utf-8-sig'))
        functions = [node for node in tree.body if isinstance(node, ast.FunctionDef) and node.name in names]
        exec(compile(ast.Module(body=functions, type_ignores=[]), str(HELPER), 'exec'), self.scope)

    @staticmethod
    def write(path, content, mode):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content.encode('utf-8'))
        path.chmod(mode)

    def artifacts(self, technology):
        request = {'rollbackRetention': 7}
        entry_points = {'Node': 'server.js', 'AspNetCore': 'Loan.dll', 'Docker': 'Dockerfile'}
        component = {'technology': technology, 'deploymentDestination': 'app',
                     'entryPoint': entry_points.get(technology), 'port': 3101}
        return self.scope['deployment_artifacts'](request, 'loan', self.project_id,
            self.root / 'ftp' / 'loan', 'vps_loan_5588a084', [component])

    def test_regenerates_worker_and_units_for_supported_project_types(self):
        for technology in ('Node', 'AspNetCore', 'Docker', 'NextJs', 'React', 'Static', 'Php'):
            with self.subTest(technology=technology):
                worker_path, worker, units, services, path_unit = self.artifacts(technology)
                compile(worker, str(worker_path), 'exec')
                deploy_unit = units[self.scope['SYSTEMD'] / 'vps-panel-deploy@loan.service']
                self.assertIn('loan.py', deploy_unit)
                self.assertIn('StandardError=journal', deploy_unit)
                self.assertIn('deploy-id.txt', units[path_unit])
                self.assertIn('deploy-id.txt', worker)
                expected = ['vps-panel-loan-1.service'] if technology in ('Node', 'AspNetCore', 'Docker', 'NextJs') else []
                self.assertEqual(expected, services)

    def test_nextjs_worker_expects_a_container_image_and_passes_the_application_port(self):
        _, worker, units, services, _ = self.artifacts('NextJs')
        unit = units[self.scope['SYSTEMD'] / services[0]]
        self.assertIn('vps-docker-image.env', worker)
        self.assertIn('vps-docker-image.tar', worker)
        self.assertNotIn('index.html', worker)
        self.assertIn('--publish 127.0.0.1:3101:3101', unit)
        self.assertIn('--env PORT=3101 $IMAGE_TAG', unit)

    def test_hosted_react_keeps_the_existing_api_service_and_requires_published_web_files(self):
        components = [
            {'technology': 'React', 'deploymentDestination': 'web'},
            {'technology': 'AspNetCore', 'deploymentDestination': 'api', 'entryPoint': 'Loan.dll',
             'port': 3101, 'hostsReact': True},
        ]
        _, worker, units, services, _ = self.scope['deployment_artifacts'](
            {}, 'loan', self.project_id, self.root / 'ftp' / 'loan', 'vps_loan_5588a084', components)
        api_directory = self.scope['APP_ROOT'] / 'loan' / 'current' / 'api'

        self.assertEqual(['vps-panel-loan-2.service'], services)
        self.assertIn(f'WorkingDirectory={api_directory}', units[self.scope['SYSTEMD'] / services[0]])
        self.assertIn('api/Loan.dll', worker)
        self.assertIn('api/wwwroot/index.html', worker)
        self.assertNotIn('web/index.html', worker)

    def test_missing_entry_point_reports_the_filename_and_removes_staging(self):
        worker_path, worker, _, _, _ = self.artifacts('AspNetCore')
        deploy_id = 'a' * 40
        incoming = self.root / 'ftp' / 'loan' / 'incoming'
        (incoming / 'app').mkdir(parents=True)
        (incoming / 'deploy-id.txt').write_text(deploy_id, encoding='ascii')
        fake_modules = {
            'fcntl': SimpleNamespace(flock=Mock(), LOCK_EX=1),
            'os': SimpleNamespace(O_CREAT=1, O_NOFOLLOW=2, O_RDWR=4, open=Mock(),
                                  fdopen=Mock(return_value=nullcontext(Mock())),
                                  fstat=Mock(return_value=SimpleNamespace(st_mode=stat.S_IFREG, st_uid=0))),
            'pathlib': SimpleNamespace(Path=lambda value: self.root / 'lock' if value.startswith('/run/lock/') else Path(value)),
            'pwd': SimpleNamespace(),
            'subprocess': SimpleNamespace(run=Mock(return_value=SimpleNamespace(returncode=0))),
        }

        def worker_import(name, *args, **kwargs):
            if name in fake_modules:
                return fake_modules[name]
            return builtins.__import__(name, *args, **kwargs)

        worker_scope = {'__builtins__': dict(vars(builtins), __import__=worker_import)}
        stderr = StringIO()
        with patch.object(sys, 'argv', [str(worker_path)]), redirect_stderr(stderr), self.assertRaises(SystemExit) as failure:
            exec(compile(worker, str(worker_path), 'exec'), worker_scope)

        self.assertEqual(1, failure.exception.code)
        self.assertIn('Deployment failed: The upload is missing the configured entry point Loan.dll.', stderr.getvalue())
        self.assertFalse((self.scope['APP_ROOT'] / 'loan' / 'releases' / f'.{deploy_id}.tmp').exists())

    def test_updates_only_the_selected_projects_artifacts(self):
        worker_path, worker, units, _, _ = self.artifacts('Node')
        workflow = self.scope['workflow_file'](self.project_id)
        sibling = self.scope['SYSTEMD'] / 'vps-panel-other-1.service'
        current = self.scope['APP_ROOT'] / 'loan' / 'current' / 'server.js'
        self.write(sibling, 'other project\n', 0o644)
        self.write(current, 'live release\n', 0o644)
        self.scope['replace_deployment_artifacts'](worker_path, worker, units, workflow, 'name: Deploy Loan\n')
        self.assertEqual('name: Deploy Loan\n', workflow.read_text(encoding='utf-8'))
        self.assertEqual(worker, worker_path.read_text(encoding='utf-8'))
        self.assertEqual('other project\n', sibling.read_text(encoding='utf-8'))
        self.assertEqual('live release\n', current.read_text(encoding='utf-8'))
        self.assertEqual([
            unittest.mock.call(['/usr/bin/systemd-analyze', 'verify', *(str(path) for path in units)]),
            unittest.mock.call(['/bin/systemctl', 'daemon-reload']),
        ], self.run.call_args_list)

    def test_failed_unit_validation_restores_existing_artifacts_and_removes_new_files(self):
        worker_path, worker, units, _, watched = self.artifacts('Node')
        workflow = self.scope['workflow_file'](self.project_id)
        self.write(worker_path, '# old worker\r\n', 0o750)
        self.write(watched, '# old path unit\r\n', 0o644)
        self.run.side_effect = [RuntimeError('systemd rejected the unit'), None]
        with self.assertRaisesRegex(RuntimeError, 'systemd rejected the unit'):
            self.scope['replace_deployment_artifacts'](worker_path, worker, units, workflow, 'name: Deploy Loan\n')
        self.assertEqual(b'# old worker\r\n', worker_path.read_bytes())
        self.assertEqual(b'# old path unit\r\n', watched.read_bytes())
        self.assertFalse(workflow.exists())
        self.assertTrue(all(not path.exists() for path in units if path != watched))
        self.run.assert_called_with(['/bin/systemctl', 'daemon-reload'], check=False)

    def test_workflow_only_change_reports_no_worker_or_unit_updates(self):
        worker_path, worker, units, _, _ = self.artifacts('React')
        workflow = self.scope['workflow_file'](self.project_id)
        artifacts = {worker_path: (worker, 0o750), workflow: ('name: Original\n', 0o640)}
        artifacts.update((path, (content, 0o644)) for path, content in units.items())
        for path, (content, mode) in artifacts.items():
            self.write(path, content, mode)

        real_stat = Path.stat

        def stat_with_posix_mode(path, **kwargs):
            info = real_stat(path, **kwargs)
            if path in artifacts:
                return SimpleNamespace(st_uid=0, st_mode=stat.S_IFREG | artifacts[path][1])
            return info

        writer = Mock(wraps=self.write)
        self.scope['atomic_write'] = writer
        replace = self.scope['replace_deployment_artifacts']
        with patch.object(Path, 'stat', autospec=True, side_effect=stat_with_posix_mode):
            self.assertEqual({workflow}, replace(worker_path, worker, units, workflow, 'name: Regenerated\n'))
            self.assertEqual(set(), replace(worker_path, worker, units, workflow, 'name: Regenerated\n'))

        writer.assert_called_once_with(workflow, 'name: Regenerated\n', 0o640)
        self.run.assert_not_called()


if __name__ == '__main__':
    unittest.main()

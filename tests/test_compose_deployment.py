# Community change: use generic deployment fixtures.
import importlib.machinery
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from types import ModuleType
import unittest
from unittest.mock import Mock, patch


source = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-helper'
loader = importlib.machinery.SourceFileLoader('compose_helper_under_test', str(source))
spec = importlib.util.spec_from_loader(loader.name, loader)
helper = importlib.util.module_from_spec(spec)
linux_modules = {name: ModuleType(name) for name in ('fcntl', 'grp', 'pwd')} if os.name == 'nt' else {}
with patch.dict(sys.modules, linux_modules):
    loader.exec_module(helper)


class ComposeDeploymentTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.state = self.root / 'state'
        self.state.mkdir()
        self.run_id = '4' * 32
        self.status_path = self.state / 'sampleapp.json'
        self.status_path.write_text(json.dumps({'runId': self.run_id, 'state': 'Queued'}), encoding='utf-8')
        self.compose = ['/usr/bin/docker', 'compose']
        self.profile = {
            'command': self.compose, 'projectDirectory': '/opt/sampleapp/SampleApp.API/deploy/production',
            'services': ['api', 'web'], 'repositories': [{'path': 'api'}, {'path': 'ui'}],
            'migrationService': 'migrate', 'healthChecks': [{'port': 5481, 'path': '/health/ready'},
                                                         {'port': 3481, 'path': '/login'}]
        }

    def deploy(self, run):
        def save(key, status):
            self.assertEqual('sampleapp', key)
            self.status_path.write_text(json.dumps(status), encoding='utf-8')

        with (patch.multiple(helper, COMPOSE_STATE=self.state, COMPOSE_PROFILES=self.root),
              patch.object(helper, 'ensure_root'),
              patch.object(helper, 'trusted_compose_path', return_value=True),
              patch.object(helper, 'compose_profile', return_value=self.profile),
              patch.object(helper, 'write_compose_status', side_effect=save),
              patch.object(helper, 'update_compose_checkouts') as update,
              patch.object(helper, 'compose_check_ready', return_value=True) as ready,
              patch.object(helper.subprocess, 'check_output', return_value='api\nweb\n'),
              patch.object(helper.subprocess, 'run', run)):
            result = helper.deploy_compose('sampleapp', self.run_id)
        update.assert_called_once_with(self.profile['repositories'])
        return result, ready.call_count, json.loads(self.status_path.read_text(encoding='utf-8'))

    def test_builds_both_services_before_backup_and_migration(self):
        run = Mock()
        result, ready_checks, status = self.deploy(run)

        self.assertEqual(result, 0)
        self.assertEqual(ready_checks, 2)
        self.assertEqual(status['state'], 'Deployed')
        self.assertEqual([call.args[0] for call in run.call_args_list], [
            self.compose + ['build', 'api', 'web', 'migrate'],
            ['/bin/bash', str(self.root / 'sampleapp' / 'backup.sh')],
            self.compose + ['run', '--rm', '--no-deps', 'migrate'],
            self.compose + ['up', '-d', '--no-build', '--no-deps', 'api', 'web']
        ])

    def test_failed_backup_leaves_migration_and_activation_unstarted(self):
        run = Mock(side_effect=[None, subprocess.CalledProcessError(1, 'backup')])
        result, ready_checks, status = self.deploy(run)

        self.assertEqual(result, 1)
        self.assertEqual(status['stage'], 'Backing up application data')
        self.assertEqual(status['state'], 'Failed')
        self.assertEqual(run.call_count, 2)
        self.assertEqual(ready_checks, 0)

    def test_failed_migration_leaves_existing_services_running(self):
        run = Mock(side_effect=[None, None, subprocess.CalledProcessError(1, 'migrate')])
        result, ready_checks, status = self.deploy(run)

        self.assertEqual(result, 1)
        self.assertEqual(status['stage'], 'Running database migration')
        self.assertEqual(status['state'], 'Failed')
        self.assertIn('migration state', status['message'])
        self.assertEqual(run.call_count, 3)
        self.assertEqual(ready_checks, 0)

    def test_repeated_request_does_not_start_another_release(self):
        with (patch.object(helper, 'COMPOSE_STATE', self.state),
              patch.object(helper, 'compose_profile', return_value=self.profile),
              patch.object(helper, 'trusted_compose_path', return_value=True),
              patch.object(helper, 'compose_status', return_value={'state': 'Running'}),
              patch.object(helper.subprocess, 'run') as run):
            with self.assertRaises(helper.SafeProvisioningError) as error:
                helper.start_compose_deployment({'key': 'sampleapp'})

        self.assertEqual(error.exception.code, 'compose-running')
        run.assert_not_called()

    def test_rejects_profile_with_flag_like_service_name(self):
        profile = self.root / 'sampleapp'
        profile.mkdir()
        settings = {'name': 'SampleApp', 'projectDirectory': '/opt/sampleapp/production', 'projectName': 'production',
                    'repositories': [{'path': '/opt/sampleapp/api', 'branch': 'master'}],
                    'services': ['api', '--privileged']}
        (profile / 'settings.json').write_text(json.dumps(settings), encoding='utf-8')
        with (patch.object(helper, 'COMPOSE_PROFILES', self.root),
              patch.object(helper, 'trusted_compose_path', return_value=True)):
            with self.assertRaises(helper.SafeProvisioningError):
                helper.compose_profile('sampleapp')

    def test_readiness_requires_expected_json_status(self):
        with patch.object(helper.http.client, 'HTTPConnection') as connect:
            response = connect.return_value.getresponse.return_value
            response.status = 200
            response.read.return_value = b'{"status":"unhealthy"}'
            check = {'port': 5481, 'path': '/health/ready', 'jsonStatus': 'healthy'}
            self.assertFalse(helper.compose_check_ready(check))
            response.read.return_value = b'{"status":"healthy"}'
            self.assertTrue(helper.compose_check_ready(check))
        connect.assert_called_with('127.0.0.1', 5481, timeout=3)

    def test_compose_worker_can_only_run_inside_its_assigned_unit(self):
        profile_unit = f'vps-panel-compose-sampleapp-{self.run_id}.service'
        with patch.object(Path, 'read_text', return_value='0::/system.slice/vps-deployment-panel.service\n'):
            self.assertFalse(helper.compose_worker_unit('sampleapp', self.run_id))
        with patch.object(Path, 'read_text', return_value=f'0::/system.slice/{profile_unit}\n'):
            self.assertTrue(helper.compose_worker_unit('sampleapp', self.run_id))

    @unittest.skipIf(os.name != 'posix' or os.geteuid() != 0 or not Path('/run').is_dir(),
                     'Requires an isolated root-owned Linux directory.')
    def test_requires_owned_profile_files_and_rejects_symlinks(self):
        with tempfile.TemporaryDirectory(dir='/run') as directory:
            folder = Path(directory)
            profile = folder / 'settings.json'
            profile.write_text('{}', encoding='utf-8')
            self.assertTrue(helper.trusted_compose_path(profile))
            link = folder / 'link.json'
            link.symlink_to(profile)
            self.assertFalse(helper.trusted_compose_path(link))
            folder.chmod(0o770)
            self.assertFalse(helper.trusted_compose_path(profile))
            folder.chmod(0o700)

    def test_managed_images_use_private_ports_volumes_and_separate_database_logins(self):
        profile = {
            'id': 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', 'https': True,
            'signingKey': 'test-signing-key', 'masterKey': 'test-master-key',
            'database': {'name': 'sampleapp', 'adminPassword': 'a' * 48, 'appPassword': 'b' * 48, 'deployPassword': 'c' * 48},
            'api': {'domain': 'api.example.test', 'hostPort': 5481, 'containerPort': 5000,
                    'readinessPath': '/health/ready', 'environment': {'DB': '{{db_user}}:{{db_password}}', 'LITERAL': '$USER',
                        'Auth__SigningKey': '{{signing_key}}', 'Secrets__MasterKey': '{{master_key}}'}},
            'web': {'domain': 'app.example.test', 'hostPort': 3481, 'containerPort': 3000,
                    'readinessPath': '/login', 'environment': {'API_URL': '{{api_url}}'}},
            'uploadsPath': '/app/files',
            'migration': {'command': ['migrate'], 'environment': {'DB': '{{db_user}}:{{db_password}}',
                'Auth__SigningKey': '{{signing_key}}', 'Secrets__MasterKey': '{{master_key}}'}},
            'setup': {'entrypoint': ['console'], 'environment': {'ADMIN_PASSWORD': 'fixture'}}
        }
        artifacts = {'api': {'commitSha': 'a' * 40}, 'web': {'commitSha': 'b' * 40}}

        document, checks = helper.managed_compose_document(profile, artifacts)

        services = document['services']
        self.assertEqual(['127.0.0.1:5481:5000'], services['api']['ports'])
        self.assertEqual(['127.0.0.1:3481:3000'], services['web']['ports'])
        self.assertNotIn('ports', services['db'])
        self.assertEqual(['database:/var/lib/postgresql'], services['db']['volumes'])
        self.assertEqual('sampleapp_app:' + 'b' * 48, services['api']['environment']['DB'])
        self.assertEqual('sampleapp_deploy:' + 'c' * 48, services['migrate']['environment']['DB'])
        for service in ('api', 'migrate'):
            self.assertEqual('test-signing-key', services[service]['environment']['Auth__SigningKey'])
            self.assertEqual('test-master-key', services[service]['environment']['Secrets__MasterKey'])
        self.assertNotIn('LITERAL', services['migrate']['environment'])
        self.assertNotIn('ADMIN_PASSWORD', services['api']['environment'])
        self.assertEqual('$$USER', services['api']['environment']['LITERAL'])
        self.assertEqual(['uploads:/app/files'], services['api']['volumes'])
        self.assertEqual([5481, 3481], [check['port'] for check in checks])
        self.assertTrue(all('build' not in item for item in services.values()))

    def test_managed_compose_routes_each_hostname_to_its_own_upstream(self):
        domains = [{'hostName': name, 'isPrimary': index == 0, 'sslEnabled': False,
                    'redirectToPrimary': False, 'redirectHttpToHttps': False}
                   for index, name in enumerate(('api.example.test', 'app.example.test'))]
        api = {'technology': 'Docker', 'route': '/', 'port': 5481, 'deploymentDestination': 'api'}
        web = {'technology': 'Docker', 'route': '/', 'port': 3481, 'deploymentDestination': 'web'}
        config = helper.render_domain_sites({'projectId': 'test'}, 'test', self.root, [api, web], domains, {},
                                            {'api.example.test': [api], 'app.example.test': [web]})
        api_config, web_config = config.split('server_name app.example.test;')
        self.assertIn('proxy_pass http://127.0.0.1:5481;', api_config)
        self.assertNotIn('127.0.0.1:3481', api_config)
        self.assertIn('proxy_pass http://127.0.0.1:3481;', web_config)
        self.assertNotIn('127.0.0.1:5481', web_config)

    def test_managed_release_loads_images_and_stops_before_activation_if_migration_fails(self):
        pending = self.root / 'sampleapp' / 'pending'
        pending.mkdir(parents=True)
        (pending / 'compose.json').write_text(json.dumps({'services': {'migrate': {}}, 'volumes': {}}), encoding='utf-8')
        (pending / 'settings.json').write_text(json.dumps({'checks': [], 'database': {'name': 'sampleapp'}, 'sql': None}), encoding='utf-8')
        for service in ('api', 'web'):
            (pending / service).mkdir()
            (pending / service / 'vps-docker-image.tar').touch()
        call_order = []

        def run(command, **kwargs):
            if 'load' in command:
                call_order.append('load-' + Path(command[-1]).parent.name)
            elif command[-1] == 'migrate':
                call_order.append('migration')
                raise subprocess.CalledProcessError(1, 'migration')
            else:
                self.fail('Unexpected command: ' + str(command))

        with (patch.object(helper, 'MANAGED_COMPOSE', self.root),
              patch.object(helper, 'ensure_root'),
              patch.object(helper, 'compose_status', return_value={'runId': self.run_id, 'state': 'Queued'}),
              patch.object(helper, 'install_compose_plugin'),
              patch.object(helper, 'write_compose_status') as status,
              patch.object(helper, 'managed_compose_database', side_effect=lambda *_: call_order.append('database')),
              patch.object(helper, 'backup_managed_compose', side_effect=lambda *_: call_order.append('backup')),
              patch.object(helper, 'managed_compose_nginx') as nginx,
              patch.object(helper.subprocess, 'run', side_effect=run)):
            self.assertEqual(1, helper.activate_managed_compose('sampleapp', self.run_id))

        self.assertEqual(['load-api', 'load-web', 'database', 'backup', 'migration'], call_order)
        self.assertEqual('Failed', status.call_args.args[1]['state'])
        nginx.assert_not_called()

    def test_status_requests_do_not_wait_for_the_provisioning_lock(self):
        profile_id = '22222222-2222-2222-2222-222222222222'
        for operation in ('listComposeProfiles', 'managedComposeStatus'):
            request = io.TextIOWrapper(io.BytesIO(json.dumps({'operation': operation, 'profileId': profile_id}).encode()))
            output = io.StringIO()
            with (patch.object(helper, 'ensure_root'), patch.object(helper.sys, 'stdin', request),
                  patch.object(helper.sys, 'stdout', output),
                  patch.object(helper, 'list_compose_profiles', return_value={'succeeded': True, 'profiles': []}),
                  patch.object(helper, 'compose_status', return_value=None),
                  patch.object(helper.fcntl, 'flock', create=True) as lock):
                helper.main()
            lock.assert_not_called()
            self.assertTrue(json.loads(output.getvalue())['succeeded'])

    def test_delete_archives_configuration_only_after_docker_removes_the_stack(self):
        profile_id = '22222222-2222-2222-2222-222222222222'
        key = 'compose-' + profile_id.replace('-', '')
        stack = self.root / key
        compose_file = stack / 'pending' / 'compose.json'
        compose_file.parent.mkdir(parents=True)
        compose_file.write_text('{}', encoding='utf-8')
        status = self.state / (key + '.json')
        status.write_text(json.dumps({'state': 'Failed'}), encoding='utf-8')
        site = self.root / 'site.conf'
        site.touch()
        enabled = self.root / 'enabled.conf'
        enabled.touch()

        def site_status(*args, **kwargs):
            return site, enabled, '' if site.exists() else None, enabled.exists()

        with (patch.multiple(helper, MANAGED_COMPOSE=self.root, COMPOSE_STATE=self.state),
              patch.object(helper, 'trusted_compose_path', return_value=True),
              patch.object(helper, 'managed_site', side_effect=site_status),
              patch.object(helper, 'reload_site') as reload_site,
              patch.object(helper, 'run') as run):
            request = {'profileId': profile_id}
            run.side_effect = subprocess.TimeoutExpired('docker compose down', 120)
            with self.assertRaises(helper.SafeProvisioningError) as error:
                helper.delete_managed_compose(request)
            self.assertEqual('compose-down-failed', error.exception.code)
            self.assertTrue(enabled.exists())
            self.assertTrue(compose_file.exists())
            reload_site.assert_not_called()

            run.reset_mock(side_effect=True)
            self.assertTrue(helper.delete_managed_compose(request)['succeeded'])
            self.assertTrue(helper.delete_managed_compose(request)['succeeded'])

        run.assert_called_once_with(['/usr/bin/docker', '--context', 'default', 'compose', '--project-name', key,
                                     '--env-file', '/dev/null', '--file', str(compose_file), 'down', '--remove-orphans'])
        reload_site.assert_called_once_with()
        self.assertFalse(site.exists())
        self.assertFalse(enabled.exists())
        self.assertFalse(stack.exists())
        self.assertFalse(status.exists())
        archived, = (self.root / '.archive').glob(key + '-*')
        self.assertEqual('{}', (archived / 'pending' / 'compose.json').read_text(encoding='utf-8'))

    def test_delete_rejects_an_active_deployment_before_touching_resources(self):
        with (patch.object(helper, 'COMPOSE_STATE', self.state),
              patch.object(helper, 'trusted_compose_path', return_value=True),
              patch.object(helper, 'compose_status', return_value={'state': 'Running'}),
              patch.object(helper, 'managed_site') as site,
              patch.object(helper, 'run') as run):
            with self.assertRaises(helper.SafeProvisioningError) as error:
                helper.delete_managed_compose({'profileId': '22222222-2222-2222-2222-222222222222'})
        self.assertEqual('compose-running', error.exception.code)
        site.assert_not_called()
        run.assert_not_called()

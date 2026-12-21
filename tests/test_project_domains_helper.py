"""Test domain rendering and host updates without invoking privileged commands."""
from datetime import datetime, timedelta, timezone
from pathlib import Path, PurePosixPath
import os
import runpy
import sys
import tempfile
from types import ModuleType, SimpleNamespace
import unittest
from unittest.mock import Mock, patch

SOURCE = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-helper'
linux_modules = {name: ModuleType(name) for name in ('fcntl', 'grp', 'pwd')} if os.name == 'nt' else {}
with patch.dict(sys.modules, linux_modules):
    HELPER = runpy.run_path(str(SOURCE))
SAFE_ERROR = HELPER['SafeProvisioningError']
HELPER['render_domain_sites'].__globals__['ACME_ROOT'] = PurePosixPath('/etc/letsencrypt')


class DomainRenderingTests(unittest.TestCase):
    def setUp(self):
        self.domains = [
            {'hostName': 'loan.example.com', 'isPrimary': True, 'sslEnabled': True,
             'redirectToPrimary': False, 'redirectHttpToHttps': True},
            {'hostName': 'www.loan.example.com', 'isPrimary': False, 'sslEnabled': True,
             'redirectToPrimary': True, 'redirectHttpToHttps': True},
        ]
        self.component = {'technology': 'Node', 'deploymentDestination': 'app',
                          'route': '/', 'port': 3101}
        self.request = {'projectId': '5588a084-a19d-4cfb-9116-15ddc53368cc'}

    def test_multiple_domains_proxy_to_one_node_port(self):
        result = HELPER['render_domain_sites'](self.request, 'loan', Path('/srv/vps-panel/apps/loan'),
                                               [self.component], [dict(item, sslEnabled=False) for item in self.domains], {})
        self.assertEqual(1, result.count('proxy_pass http://127.0.0.1:3101;'))
        self.assertIn('server_name loan.example.com;', result)
        self.assertIn('server_name www.loan.example.com;', result)

    def test_hosted_react_routes_the_entire_site_to_the_existing_api_port(self):
        components = [
            {'technology': 'React', 'deploymentDestination': 'web', 'route': '/'},
            {'technology': 'AspNetCore', 'deploymentDestination': 'api', 'route': '/api',
             'port': 3101, 'hostsReact': True},
        ]
        result = '\n'.join(HELPER['nginx_routes'](Path('/srv/vps-panel/apps/loan'), components))
        self.assertIn('location / {', result)
        self.assertIn('proxy_pass http://127.0.0.1:3101;', result)
        self.assertNotIn('location /api/', result)
        self.assertNotIn('try_files', result)

    def test_secondary_redirect_preserves_path_and_query(self):
        result = HELPER['render_domain_sites'](self.request, 'loan', Path('/srv/vps-panel/apps/loan'),
                                               [self.component], self.domains,
                                               {'loan.example.com': 'vps-panel-loan',
                                                'www.loan.example.com': 'vps-panel-loan-www'})
        self.assertIn('return 301 https://loan.example.com$request_uri;', result)
        self.assertIn('ssl_certificate /etc/letsencrypt/live/vps-panel-loan-www/fullchain.pem;', result)

    def test_secondary_domain_can_serve_application_without_redirect(self):
        self.domains[1]['redirectToPrimary'] = False
        result = HELPER['render_domain_sites'](self.request, 'loan', Path('/srv/vps-panel/apps/loan'),
                                               [self.component], [dict(item, sslEnabled=False) for item in self.domains], {})
        self.assertNotIn('return 301 https://loan.example.com$request_uri;', result)
        self.assertEqual(2, result.count('proxy_pass http://127.0.0.1:3101;'))

    def test_duplicate_and_invalid_domains_are_rejected(self):
        validate = HELPER['validate_domains']
        with self.assertRaises(HELPER['SafeProvisioningError']):
            validate(self.domains + [dict(self.domains[0])])
        with self.assertRaises(HELPER['SafeProvisioningError']):
            validate([dict(self.domains[0], hostName='evil.example.com; return 200')])

    def test_runtime_routes_are_shared_between_independent_domains(self):
        app_dir = Path('/srv/vps-panel/apps/loan')
        domains = [dict(item, redirectToPrimary=False, sslEnabled=False) for item in self.domains]
        for technology in ('Static', 'React', 'Php', 'AspNetCore', 'Docker', 'NextJs'):
            with self.subTest(technology=technology), patch.object(Path, 'glob', return_value=[Path('/run/php/php-fpm.sock')]):
                config = HELPER['render_domain_sites'](self.request, 'loan', app_dir,
                    [dict(self.component, technology=technology)], domains, {})
                if technology in ('Static', 'React', 'Php'):
                    self.assertEqual(2, config.count(f"root {app_dir / 'current'};"))
                else:
                    self.assertEqual(2, config.count('proxy_pass http://127.0.0.1:3101;'))
                if technology == 'Php':
                    self.assertEqual(2, config.count('fastcgi_pass unix:'))
                if technology == 'React':
                    self.assertEqual(2, config.count('try_files $uri $uri/ /index.html;'))

    def test_https_secondary_redirect_uses_primary_available_scheme(self):
        self.domains[0]['sslEnabled'] = False
        config = HELPER['render_domain_sites'](self.request, 'loan', Path('/srv/vps-panel/apps/loan'),
            [self.component], self.domains, {'www.loan.example.com': 'vps-panel-loan-www'})
        self.assertEqual(2, config.count('return 301 http://loan.example.com$request_uri;'))

    def test_pending_tls_serves_acme_and_maintenance_without_proxying(self):
        config = HELPER['render_domain_sites'](self.request, 'loan', Path('/srv/vps-panel/apps/loan'),
            [self.component], self.domains, {})
        self.assertEqual(2, config.count('/.well-known/acme-challenge/'))
        self.assertEqual(2, config.count('return 503;'))
        self.assertNotIn('proxy_pass', config)

    def test_local_domains_listen_on_loopback_with_project_alias(self):
        config = HELPER['render_domain_sites'](dict(self.request, localOnly=True), 'loan', Path('/srv/vps-panel/apps/loan'),
            [self.component], self.domains, {})
        self.assertIn('server_name loan.example.com loan.localhost;', config)
        self.assertEqual(2, config.count('listen 127.0.0.1:80;'))
        self.assertIn('proxy_pass http://127.0.0.1:3101;', config)
        self.assertNotIn('return 503;', config)

    def test_wildcard_has_a_one_label_pattern_and_cannot_be_primary(self):
        wildcard = dict(self.domains[1], hostName='*.example.com')
        domains = HELPER['validate_domains']([self.domains[0], wildcard])
        config = HELPER['render_domain_sites'](self.request, 'loan', Path('/srv/vps-panel/apps/loan'),
            [self.component], domains, {})
        self.assertIn('server_name ~^[a-z0-9-]+[.]example[.]com$;', config)
        self.assertIn('*.example.com', list(HELPER['server_names'](config)))
        with self.assertRaises(SAFE_ERROR):
            HELPER['validate_domains']([dict(wildcard, isPrimary=True, redirectToPrimary=False)])


class DomainConfigurationTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        root = Path(temporary.name)
        self.site = root / 'site.conf'
        self.link = root / 'enabled.conf'
        self.old = '# Managed by VPS Panel: 5588a084-a19d-4cfb-9116-15ddc53368cc\noriginal'
        self.site.write_text(self.old, encoding='utf-8')
        self.expiry = datetime.now(timezone.utc) + timedelta(days=30)
        self.primary = 'loan.example.com'
        self.secondary = 'loan.example.net'
        self.request = {'operation': 'configureDomains', 'projectKey': 'loan',
                        'projectId': '5588a084-a19d-4cfb-9116-15ddc53368cc',
                        'components': [{'technology': 'Node', 'deploymentDestination': '.',
                                        'route': '/', 'port': 3101, 'entryPoint': 'server.js'}],
                        'domains': [{'hostName': host, 'isPrimary': host == self.primary,
                                     'sslEnabled': True, 'redirectToPrimary': False, 'redirectHttpToHttps': True}
                                    for host in (self.primary, self.secondary)]}
        self.backup = root / 'backup' / self.request['projectId'] / self.site.name
        self.reloads = []
        self.reload = Mock(side_effect=lambda: self.reloads.append(self.site.read_text(encoding='utf-8')))
        self.issue = Mock(side_effect=lambda _, host, force: (HELPER['domain_cert_name']('loan', host), self.expiry))
        self.scope = HELPER['configure_domains'].__globals__
        replacements = dict(managed_site=Mock(return_value=(self.site, self.link, self.old, True)),
                            validate_site_names=Mock(), certificate_expiry=Mock(side_effect=lambda name, host: self.expiry
                                if name == 'vps-panel-loan' and host == self.primary else None),
                            ensure_certificate_renewal=Mock(), reload_site=self.reload, issue_certificate=self.issue,
                            SITE_BACKUPS=root / 'backup', APP_ROOT=root / 'apps',
                            MAINTENANCE_PAGE=root / 'maintenance.html', atomic_write=self.store)
        patcher = patch.dict(self.scope, replacements)
        patcher.start()
        self.addCleanup(patcher.stop)

    @staticmethod
    def store(path, data, mode):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(data, encoding='utf-8')

    def test_new_domain_certificate_keeps_existing_certificate_and_reloads_validated_site(self):
        result = HELPER['configure_domains'](self.request)
        self.assertTrue(result['succeeded'])
        self.assertEqual(['Active', 'Active'], [item['status'] for item in result['certificates']])
        self.issue.assert_called_once_with('loan', self.secondary, force=False)
        self.assertEqual(self.old, self.backup.read_text(encoding='utf-8'))
        self.assertEqual(2, len(self.reloads))
        self.assertTrue(all('/vps-panel-loan/fullchain.pem' in site for site in self.reloads))
        self.assertNotIn(HELPER['domain_cert_name']('loan', self.secondary), self.reloads[0])
        self.assertIn(HELPER['domain_cert_name']('loan', self.secondary), self.reloads[1])
        self.scope['ensure_certificate_renewal'].assert_called_once()

    def test_certificate_status_reports_when_a_configured_certificate_disappears(self):
        site = HELPER['render_domain_sites'](self.request, 'loan', self.site.parent,
            self.request['components'], self.request['domains'], {
                self.primary: 'vps-panel-loan',
                self.secondary: HELPER['domain_cert_name']('loan', self.secondary),
            })
        self.scope['managed_site'].return_value = (self.site, self.link, site, True)

        result = HELPER['read_domain_certificates'](self.request)

        self.assertEqual([
            {'hostName': self.primary, 'status': 'Active', 'expiresAt': self.expiry.isoformat()},
            {'hostName': self.secondary, 'status': 'Pending SSL', 'expiresAt': None},
        ], result['certificates'])

    def test_missing_dns_saves_http_domain_and_keeps_working_https(self):
        self.issue.side_effect = SAFE_ERROR('dns-pending', 'DNS', 'Point public DNS at this VPS.')
        result = HELPER['configure_domains'](self.request)
        self.assertEqual(['Active', 'Pending DNS'], [item['status'] for item in result['certificates']])
        self.assertEqual('Point public DNS at this VPS.', result['certificates'][1]['safeError'])
        self.assertIn('server_name loan.example.net;', self.reloads[-1])
        self.assertIn('/vps-panel-loan/fullchain.pem', self.reloads[-1])

    def test_local_provisioning_skips_certificate_issuance(self):
        result = HELPER['configure_domains'](dict(self.request, localOnly=True))
        self.assertEqual(['Disabled', 'Disabled'], [item['status'] for item in result['certificates']])
        self.issue.assert_not_called()

    def test_failed_nginx_validation_restores_previous_configuration(self):
        self.reload.side_effect = [SAFE_ERROR('nginx-config-invalid', 'Nginx', 'Invalid configuration'), None]
        with self.assertRaisesRegex(SAFE_ERROR, 'Invalid configuration'):
            HELPER['configure_domains'](self.request)
        self.assertEqual(2, self.reload.call_count)
        self.issue.assert_not_called()
        self.assertEqual(self.old, self.site.read_text(encoding='utf-8'))
        self.assertEqual(self.old, self.backup.read_text(encoding='utf-8'))

    def test_nginx_duplicate_warning_blocks_reload(self):
        run = Mock(return_value=SimpleNamespace(returncode=0, stderr='conflicting server name loan.example.net'))
        with patch.dict(self.scope, run=run):
            with self.assertRaisesRegex(SAFE_ERROR, 'duplicate server name'):
                HELPER['reload_site']()
        run.assert_called_once_with(['/usr/sbin/nginx', '-t'], check=False)

    def test_renewal_targets_one_hostname_and_failed_renewal_rolls_back(self):
        self.issue.side_effect = SAFE_ERROR('certificate-failed', 'Issuing SSL', 'ACME rejected renewal')
        with self.assertRaisesRegex(SAFE_ERROR, 'ACME rejected renewal'):
            HELPER['configure_domains'](dict(self.request, renewHost=self.primary))
        self.issue.assert_called_once_with('loan', self.primary, force=True)
        self.assertEqual(self.old, self.site.read_text(encoding='utf-8'))

    def test_successful_manual_renewal_switches_only_selected_certificate(self):
        result = HELPER['configure_domains'](dict(self.request, renewHost=self.primary))
        self.assertTrue(result['succeeded'])
        self.issue.assert_called_once_with('loan', self.primary, force=True)
        self.assertIn(HELPER['domain_cert_name']('loan', self.primary), self.reloads[-1])
        self.assertNotIn(HELPER['domain_cert_name']('loan', self.secondary), self.reloads[-1])

    def test_primary_change_and_removal_update_only_site_configuration(self):
        primary = dict(self.request['domains'][1], isPrimary=True, sslEnabled=False)
        result = HELPER['configure_domains'](dict(self.request, domains=[primary], reconcileOnly=True))
        self.assertTrue(result['succeeded'])
        self.assertIn('server_name loan.example.net;', self.reloads[-1])
        self.assertNotIn('server_name loan.example.com;', self.reloads[-1])
        self.issue.assert_not_called()

    def test_overlap_in_other_nginx_site_prevents_any_mutation(self):
        nginx_available = self.site.parent / 'sites-available'
        nginx_enabled = self.site.parent / 'sites-enabled'
        nginx_enabled.mkdir()
        (nginx_enabled / 'other.conf').write_text('server { server_name *.example.net; }', encoding='utf-8')
        validate = HELPER['validate_site_names']
        with patch.dict(self.scope, NGINX_AVAILABLE=nginx_available, NGINX_ENABLED=nginx_enabled, validate_site_names=validate):
            with self.assertRaisesRegex(SAFE_ERROR, 'overlaps another enabled Nginx site'):
                HELPER['configure_domains'](self.request)
        self.reload.assert_not_called()
        self.assertEqual(self.old, self.site.read_text(encoding='utf-8'))

    def test_certbot_uses_fixed_arguments_for_dns_and_renewal(self):
        wildcard = '*.example.net'
        run = Mock(return_value=SimpleNamespace(returncode=0))
        with patch.dict(self.scope, certbot_path=lambda: '/usr/bin/certbot', run=run,
                        certificate_expiry=lambda *_: self.expiry,
                        dns_challenge_arguments=lambda _: ['--manual', '--preferred-challenges', 'dns']):
            name, _ = HELPER['issue_certificate']('loan', wildcard, force=True)
        command = run.call_args.args[0]
        self.assertEqual(['/usr/bin/certbot', 'certonly'], command[:2])
        self.assertEqual(['--cert-name', name, '-d', wildcard, '--force-renewal'], command[-5:])


if __name__ == '__main__':
    unittest.main()

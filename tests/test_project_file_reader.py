import importlib.machinery
import importlib.util
import os
from pathlib import Path, PurePosixPath
import sys
from types import ModuleType
import hashlib
import tempfile
import unittest
from unittest.mock import patch


source = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-helper'
loader = importlib.machinery.SourceFileLoader('file_helper_under_test', str(source))
spec = importlib.util.spec_from_loader(loader.name, loader)
helper = importlib.util.module_from_spec(spec)
linux_modules = {name: ModuleType(name) for name in ('fcntl', 'grp', 'pwd')} if os.name == 'nt' else {}
with patch.dict(sys.modules, linux_modules):
    loader.exec_module(helper)


class ProjectFileReaderTests(unittest.TestCase):
    def test_nginx_configuration_includes_additional_domains(self):
        request = {'projectId': 'a' * 36}
        root = PurePosixPath('/srv/vps-panel/apps/demo')
        hosts = ('example.test', 'api.example.test', 'www.example.test', 'other.example.test')
        domains = [{'hostName': host, 'isPrimary': index == 0, 'sslEnabled': False,
                    'redirectToPrimary': False, 'redirectHttpToHttps': False} for index, host in enumerate(hosts)]
        component = {'technology': 'Static', 'deploymentDestination': '.', 'route': '/'}
        config = helper.render_domain_sites(request, 'demo', root, [component], domains, {})
        for host in hosts:
            self.assertIn(f'server_name {host};', config)
        self.assertIn('error_page 502 503 504 =503 /__maintenance.html;', config)
        self.assertIn('if (!-d /srv/vps-panel/apps/demo/current) { return 503; }', config)

        component = {'technology': 'Node', 'deploymentDestination': '.', 'route': '/', 'port': 3001}
        domains = [dict(item, sslEnabled=True) for item in domains]
        with patch.multiple(helper, ACME_ROOT=PurePosixPath('/etc/letsencrypt'),
                            MAINTENANCE_PAGE=PurePosixPath('/var/www/vps-panel/maintenance.html')):
            proxy = helper.render_domain_sites(request, 'demo', root, [component], domains,
                                               {host: f'vps-panel-demo-{index}' for index, host in enumerate(hosts)})
        self.assertIn('proxy_intercept_errors on;', proxy)
        self.assertIn('alias /var/www/vps-panel/maintenance.html;', proxy)
        self.assertIn('Strict-Transport-Security', proxy)

    @unittest.skipIf(os.name == 'nt', 'Requires Linux file ownership and descriptor-relative filesystem access.')
    def test_lists_and_previews_only_active_release_without_following_links(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            apps = root / 'apps'
            sites = root / 'sites'
            sites.mkdir()
            project_id = 'a' * 36
            key = 'demo'
            site = sites / 'vps-panel-demo.conf'
            site.write_text('# Managed by VPS Panel: ' + project_id + '\n')
            release = apps / key / 'releases' / ('b' * 40)
            (release / 'assets').mkdir(parents=True)
            (release / 'index.html').write_text('<h1>Ready</h1>')
            (release / 'assets' / 'site.css').write_text('body{}')
            (release / '.env').write_text('SECRET=value')
            (release / 'escape').symlink_to(root)
            (apps / key / 'current').symlink_to(release)
            request = {'operation': 'readProjectFiles', 'projectId': project_id, 'projectKey': key, 'domain': 'demo.test', 'path': ''}
            with patch.object(helper, 'APP_ROOT', apps), patch.object(helper, 'NGINX_AVAILABLE', sites):
                listing = helper.read_project_files(request)
                self.assertEqual([item['name'] for item in listing['entries']], ['assets', 'index.html'])
                preview = helper.read_project_files({**request, 'path': 'index.html'})
                self.assertEqual(preview['content'], '<h1>Ready</h1>')
                for path in ('../index.html', '.env', 'escape', 'assets/../../index.html'):
                    with self.subTest(path=path), self.assertRaises(helper.SafeProvisioningError):
                        helper.read_project_files({**request, 'path': path})
                with self.assertRaises(helper.SafeProvisioningError):
                    helper.read_project_files({**request, 'projectId': 'c' * 36})
                with patch.object(helper, 'ROOT', root), patch.object(helper, 'LOCK_ROOT', root):
                    original_hash = hashlib.sha256(b'<h1>Ready</h1>').hexdigest()
                    saved = helper.save_project_file({**request, 'operation': 'saveProjectFile', 'path': 'index.html',
                        'content': '<h1>Changed</h1>', 'expectedHash': original_hash})
                    self.assertTrue(saved['succeeded'])
                    self.assertEqual((release / 'index.html').read_text(), '<h1>Changed</h1>')
                    self.assertEqual((root / 'file-backups' / key / saved['backupId']).read_text(), '<h1>Ready</h1>')
                    with self.assertRaises(helper.SafeProvisioningError):
                        helper.save_project_file({**request, 'operation': 'saveProjectFile', 'path': 'index.html',
                            'content': 'stale', 'expectedHash': original_hash})


if __name__ == '__main__':
    unittest.main()

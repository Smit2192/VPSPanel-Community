import importlib.machinery
import importlib.util
import os
from pathlib import Path
import sys
from types import ModuleType
import unittest
from unittest.mock import patch


source = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-helper'
loader = importlib.machinery.SourceFileLoader('database_access_helper', str(source))
spec = importlib.util.spec_from_loader(loader.name, loader)
helper = importlib.util.module_from_spec(spec)
linux_modules = {name: ModuleType(name) for name in ('fcntl', 'grp', 'pwd')} if os.name == 'nt' else {}
with patch.dict(sys.modules, linux_modules):
    loader.exec_module(helper)


class DatabaseAccessHelperTests(unittest.TestCase):
    def setUp(self):
        self.request = {'operation': 'configureDatabaseAccess', 'projectId': '11111111-1111-1111-1111-111111111111',
            'projectKey': 'smoketest', 'engine': 'PostgreSQL', 'databaseName': 'vp_smoketest_11111111',
            'username': 'vp_smoketest_11111111_app', 'databasePassword': 'Db!9' + 'a' * 40,
            'accessMode': 'FixedIp', 'allowedIp': '8.8.8.8'}

    def test_rejects_other_project_identity_and_non_public_ip(self):
        for changes in ({'projectKey': 'other'}, {'databaseName': 'postgres'}, {'username': 'postgres'},
                        {'databasePassword': 'wrong'}, {'allowedIp': '127.0.0.1'}, {'allowedIp': 'bad'}):
            with self.subTest(changes=changes), patch.object(helper, 'database_inventory', return_value={
                    'engines': [{'engine': 'PostgreSQL', 'running': True, 'databases': ['vp_smoketest_11111111']}]}), self.assertRaises(helper.SafeProvisioningError):
                helper.configure_database_access({**self.request, **changes})

    def test_firewall_rules_are_scoped_to_engine_port_and_ip(self):
        calls = []
        def run(command, **kwargs):
            calls.append(command)
            return type('Result', (), {'returncode': 0})()
        with patch.object(helper.subprocess, 'run', side_effect=run):
            helper.reconcile_database_firewall({}, {'a': {'engine': 'PostgreSQL', 'mode': 'FixedIp', 'ip': '8.8.8.8'}})
        self.assertEqual(calls, [['/usr/sbin/ufw', 'allow', 'from', '8.8.8.8', 'to', 'any', 'port', '5432', 'proto', 'tcp']])

    def test_custom_database_name_is_passed_to_engine(self):
        request = {'operation': 'createProjectDatabase', 'projectId': self.request['projectId'],
            'projectKey': 'smoketest', 'engine': 'PostgreSQL', 'databaseName': 'CustomerData_2026',
            'databasePassword': self.request['databasePassword']}
        with patch.object(helper, 'database_inventory', return_value={'engines': [
                {'engine': 'PostgreSQL', 'running': True, 'databases': []}]}), \
                patch.object(helper.subprocess, 'run', return_value=type('Result', (), {'returncode': 0})()) as run:
            result = helper.create_project_database(request)
        self.assertEqual(result['databaseName'], 'customerdata_2026')
        self.assertIn('CREATE DATABASE customerdata_2026', run.call_args.kwargs['input'])

    def test_existing_postgres_database_uses_its_lowercase_name(self):
        request = {**self.request, 'databaseName': 'CustomerData_2026', 'accessMode': 'Invalid'}
        with patch.object(helper, 'database_inventory', return_value={'engines': [
                {'engine': 'PostgreSQL', 'running': True, 'databases': ['customerdata_2026']}]}):
            with self.assertRaises(helper.SafeProvisioningError) as error:
                helper.configure_database_access(request)
        self.assertEqual(error.exception.code, 'invalid-access-mode')

    def test_rejects_invalid_custom_database_name(self):
        request = {'operation': 'createProjectDatabase', 'projectId': self.request['projectId'],
            'projectKey': 'smoketest', 'engine': 'PostgreSQL', 'databaseName': 'bad-name;',
            'databasePassword': self.request['databasePassword']}
        with patch.object(helper, 'database_inventory', return_value={'engines': [
                {'engine': 'PostgreSQL', 'running': True, 'databases': []}]}), self.assertRaises(helper.SafeProvisioningError):
            helper.create_project_database(request)


if __name__ == '__main__':
    unittest.main()

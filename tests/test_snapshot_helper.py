"""Pure helper tests: never start a server export or invoke root commands."""
import ast
from pathlib import Path
import unittest

SOURCE = Path(__file__).resolve().parents[1] / 'scripts' / 'vps-panel-snapshot-helper'

class SnapshotHelperTests(unittest.TestCase):
    def setUp(self):
        self.tree = ast.parse(SOURCE.read_text())
        method = next(n for n in self.tree.body if isinstance(n, ast.FunctionDef) and n.name == 'job_path')
        import re
        self.scope = {'ROOT': Path('/safe/snapshots'), 're': re}
        exec(compile(ast.Module(body=[method], type_ignores=[]), str(SOURCE), 'exec'), self.scope)

    def test_identifier_cannot_escape_root(self):
        for value in ['../etc', '/etc/passwd', '', None, 'a' * 31, 'A' * 32, 'a' * 32 + '/..']:
            with self.subTest(value=value), self.assertRaises(ValueError):
                self.scope['job_path'](value)
        self.assertEqual(self.scope['job_path']('a' * 32), Path('/safe/snapshots') / ('a' * 32))

    def test_export_excludes_its_own_storage_and_virtual_filesystems(self):
        assignment = next(n for n in self.tree.body if isinstance(n, ast.Assign) and any(isinstance(t, ast.Name) and t.id == 'EXCLUDES' for t in n.targets))
        exec(compile(ast.Module(body=[assignment], type_ignores=[]), str(SOURCE), 'exec'), self.scope)
        exclusions = self.scope['EXCLUDES']
        for path in ['/proc', '/sys', '/dev', '/run', '/mnt', '/media', str(self.scope['ROOT'])]:
            self.assertIn(path, exclusions)

if __name__ == '__main__':
    unittest.main()

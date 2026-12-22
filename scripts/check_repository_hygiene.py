"""Validate community documentation links and common private-file exclusions.

This is a lightweight hygiene check, not a vulnerability or secrets scanner.
It reports no sensitive file names or data when credential-like names are found.
"""
from pathlib import Path
from urllib.parse import unquote, urlsplit
import re
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
documents = ["README.md", "Docs/README.md", "CONTRIBUTING.md",
             "SECURITY.md", "CODE_OF_CONDUCT.md"]
links = re.compile(r"\]\(([^\s)]+)\)")
errors = []

for doc in documents:
    path = root / doc
    if not path.is_file():
        errors.append("Required document missing: " + doc)
        continue
    text = path.read_text(encoding="utf-8")
    for link in links.findall(text):
        u = urlsplit(link)
        if u.scheme or u.netloc or not u.path:
            continue
        target = (path.parent / unquote(u.path)).resolve()
        if root not in target.parents and target != root:
            errors.append(f"{doc}: link outside repository")
        elif not target.exists():
            errors.append(f"{doc}: missing local target {u.path}")

tracked = subprocess.check_output(["git", "ls-files", "-z"], cwd=root).decode().split("\0")
bad_names = {".env", "secrets.json", "panel.env", "panel-login.txt",
             "appsettings.production.json"}
bad_ext = {".pfx", ".p12", ".pem", ".key", ".kdbx", ".jks", ".keystore", ".log", ".bak"}
private_count = 0
for name in filter(None, tracked):
    p = Path(name)
    basename = p.name.lower()
    if (basename in bad_names or
            (basename.startswith(".env.") and basename != ".env.example") or
            p.suffix.lower() in bad_ext):
        private_count += 1
if private_count:
    errors.append(f"{private_count} tracked file(s) match private-config/key/backup/log naming patterns. Review locally before pushing.")

if errors:
    print("\n".join(errors), file=sys.stderr)
    raise SystemExit(1)
print(f"Validated {len(documents)} community documents and {len(list(filter(None, tracked)))} tracked filenames.")

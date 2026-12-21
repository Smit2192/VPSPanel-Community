"""Opt-in smoke test against the local WSL instance. Creates and removes fixtures.

Run as WSL root with PANEL_ACCESS_SMOKE=1. Uses protected local credentials;
never prints passwords. Not intended for a production server.
"""
import html
import http.cookiejar
import json
import io
import os
from pathlib import Path
import re
import secrets
import string
import ssl
import subprocess
import time
import unittest
import urllib.error
import urllib.parse
import urllib.request
import uuid
import zipfile


@unittest.skipUnless(os.environ.get("PANEL_ACCESS_SMOKE") == "1", "Local WSL HTTP smoke test is opt-in")
# Community change: generate every character independently.
def random_password():
    groups = (string.ascii_uppercase, string.ascii_lowercase, string.digits, "!_-")
    alphabet = "".join(groups)
    while True:
        value = "".join(secrets.choice(alphabet) for _ in range(40))
        if all(any(c in group for c in value) for group in groups):
            return value


class UserAccessHttpTests(unittest.TestCase):
    def test_full_access_scoped_access_and_revocation(self):
        base = "https://localhost:5443"
        suffix = secrets.token_hex(6)
        email = f"scope-{suffix}@example.test"
        full_email = f"admin-{suffix}@example.test"
        password = random_password()
        project_a, project_b = str(uuid.uuid4()), str(uuid.uuid4())
        wizard_key = f"wizard-{suffix}"
        sa = Path("/etc/vps-panel-wsl/sql-admin-password").read_text().strip()

        def sql(query):
            result = subprocess.run(["/opt/mssql-tools18/bin/sqlcmd", "-S", "127.0.0.1", "-U", "sa",
                "-C", "-b", "-I", "-h", "-1", "-W", "-d", "vps_deployment_panel", "-Q", "SET NOCOUNT ON; " + query],
                env={**os.environ, "SQLCMDPASSWORD": sa}, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, "SQL fixture operation failed: " + result.stdout + result.stderr)
            return result.stdout.strip()

        def client():
            return urllib.request.build_opener(urllib.request.HTTPSHandler(context=ssl._create_unverified_context()),
                urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))

        def request(browser, path, fields=None):
            data = urllib.parse.urlencode(fields, doseq=True).encode() if fields is not None else None
            try:
                with browser.open(base + path, data=data, timeout=30) as response:
                    return response.status, response.geturl(), response.read().decode()
            except urllib.error.HTTPError as error:
                return error.code, error.geturl(), error.read().decode()

        def post(browser, path, fields, submit_path=None):
            status, _, body = request(browser, path)
            self.assertEqual(status, 200)
            token = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', body)
            self.assertIsNotNone(token, "Antiforgery token missing")
            return request(browser, submit_path or path, {**fields, "__RequestVerificationToken": html.unescape(token.group(1))})

        def login(address, secret):
            browser = client()
            status, url, _ = post(browser, "/Login", {"Input.Email": address, "Input.Password": secret})
            self.assertEqual(status, 200)
            self.assertNotIn("/Login", url, "Sign-in failed")
            return browser

        for attempt in range(30):
            try:
                if request(client(), "/healthz")[0] == 200:
                    break
            except urllib.error.URLError:
                pass
            time.sleep(1)
        else:
            self.fail("Local panel did not become ready")

        try:
            for project_id, label in [(project_a, "A"), (project_b, "B")]:
                sql(f"INSERT INTO Projects (Id,Name,NameNormalized,[Key],Domain,RepositoryUrl,Branch,Environment,SslEnabled,Strategy,RollbackRetention,CreatedAt) "
                    f"VALUES ('{project_id}','Access {label} {suffix}','ACCESS {label} {suffix}','access-{label.lower()}-{suffix}',"
                    f"'{label.lower()}-{suffix}.example.test','','main','Test',0,'Together',5,SYSDATETIMEOFFSET());")
            credentials = dict(line.split(": ", 1) for line in Path("/home/panel-dev/panel-login.txt").read_text().splitlines())
            admin = login(credentials["Email"], credentials["Password"])
            github_status = request(admin, "/GitHub/Api/Status")
            self.assertEqual(github_status[0], 200)
            self.assertNotIn("clientSecret", github_status[2])
            self.assertNotIn("accessToken", github_status[2])
            self.assertEqual(request(client(), "/GitHub/Callback?code=untrusted&state=untrusted")[0], 400)
            self.assertEqual(request(client(), "/GitHub/Api/Status")[0], 401)
            self.assertEqual(request(admin, "/GitHub/Finish", {})[0], 400)
            self.assertEqual(request(admin, "/Users/Create", {"Email": email, "Password": password})[0], 400)
            fields = {"Email": email, "Password": password, "Enabled": "true", "ProjectIds": [project_a]}
            weak = post(admin, "/Users/Create", {**fields, "Password": "lowercasepassword"})
            self.assertIn("/Users/Create", weak[1])
            self.assertEqual(sql(f"SELECT COUNT(*) FROM AspNetUsers WHERE Email='{email}'"), "0")
            invalid = post(admin, "/Users/Create", {**fields, "ProjectIds": [str(uuid.uuid4())]})
            self.assertIn("Select existing projects", invalid[2])
            self.assertEqual(sql(f"SELECT COUNT(*) FROM AspNetUsers WHERE Email='{email}'"), "0")
            created = post(admin, "/Users/Create", fields)
            self.assertTrue(created[1].endswith("/Users"), "Scoped account creation failed")
            member = login(email, password)
            wizard_fields = {
                "SetupTemplate": "static", "Name": f"Wizard {suffix}", "Key": wizard_key,
                "Domain": f"wizard-{suffix}.example.test", "RepositoryUrl": "https://github.com/example/site",
                "Branch": "main", "Environment": "Staging", "SslEnabled": "false", "Strategy": "Together",
                "RollbackRetention": "5", "ComponentCount": "1", "Components[0].Name": "Website",
                "Components[0].Technology": "Static", "Components[0].SourceDirectory": ".",
                "Components[0].OutputDirectory": ".", "Components[0].DeploymentDestination": "app",
                "Components[0].Route": "/", "AssignedUserIds": [sql(f"SELECT Id FROM AspNetUsers WHERE Email='{email}'")]
            }
            wizard_fields["EnvironmentVariables"] = ""
            invalid_wizard = post(admin, "/Projects/Create", {**wizard_fields, "AssignedUserIds": ["missing-user"],
                "EnvironmentVariables": "PRIVATE_TEST_VALUE=do-not-render-this-value\nbad-variable"})
            self.assertIn("Select existing users", invalid_wizard[2])
            self.assertIn("Environment", invalid_wizard[2])
            self.assertNotIn("do-not-render-this-value", invalid_wizard[2])
            self.assertEqual(sql(f"SELECT COUNT(*) FROM Projects WHERE [Key]='{wizard_key}'"), "0")
            wizard_created = post(admin, "/Projects/Create", wizard_fields)
            self.assertIn("/Projects/Details/", wizard_created[1], "Wizard project creation failed")
            wizard_id = sql(f"SELECT Id FROM Projects WHERE [Key]='{wizard_key}'")
            self.assertEqual(request(member, f"/Workspace/Details/{wizard_id}")[0], 200)
            self.assertEqual(sql(f"SELECT COUNT(*) FROM ProvisioningJobs WHERE ProjectId='{wizard_id}'"), "1")
            deployments_page = request(admin, f"/Projects/Deployments/{wizard_id}")
            self.assertEqual(deployments_page[0], 200)
            self.assertIn("Server setup jobs", deployments_page[2])
            self.assertRegex(deployments_page[2], r'aria-current="page"[^>]*>Deployments</a>')
            domains_page = request(admin, f"/Projects/Domains/{wizard_id}")
            self.assertEqual(domains_page[0], 200)
            self.assertIn(f"wizard-{suffix}.example.test", domains_page[2])
            self.assertIn("No certificate data recorded", domains_page[2])
            self.assertRegex(domains_page[2], r'aria-current="page"[^>]*>Domains &amp; SSL</a>')
            self.assertEqual(request(admin, f"/Projects/Domains/{uuid.uuid4()}")[0], 404)
            self.assertEqual(request(member, "/GitHub/Api/Status")[0], 403)
            revoked = post(admin, f"/Projects/Access/{wizard_id}", {})
            self.assertEqual(revoked[0], 200)
            self.assertEqual(request(member, f"/Workspace/Details/{wizard_id}")[0], 404)
            invalid_sharing = post(admin, f"/Projects/Access/{wizard_id}", {"AssignedUserIds": ["missing-user"]})
            self.assertIn("Select existing users", invalid_sharing[2])
            shared = post(admin, f"/Projects/Access/{wizard_id}", {"AssignedUserIds": wizard_fields["AssignedUserIds"]})
            self.assertEqual(shared[0], 200)
            self.assertEqual(request(member, f"/Workspace/Details/{wizard_id}")[0], 200)
            listing = request(member, "/Workspace")[2]
            self.assertIn(f"Access A {suffix}", listing)
            self.assertNotIn(f"Access B {suffix}", listing)
            self.assertEqual(request(member, f"/Workspace/Details/{project_a}")[0], 200)
            self.assertEqual(request(member, f"/Workspace/Details/{project_b}")[0], 404)
            for path in ["/Users", "/Projects", "/Backups", "/Monitoring/System", "/Notifications"]:
                result = request(member, path)
                self.assertTrue(result[0] == 403 or "AccessDenied" in result[1], path)
            self.assertEqual(request(member, "/api/monitoring/system")[0], 403)
            full = post(admin, "/Users/Create", {"Email": full_email, "Password": password, "Enabled": "true", "FullAccess": "true"})
            self.assertTrue(full[1].endswith("/Users"), "Full-access account creation failed")
            full_admin = login(full_email, password)
            self.assertFalse(json.loads(request(full_admin, "/GitHub/Api/Status")[2])["connected"])
            deploy_path = f"/Projects/{wizard_id}/Deploy"
            deploy_plan = request(full_admin, deploy_path)
            self.assertEqual(deploy_plan[0], 200)
            self.assertIn("Connect your GitHub account before deploying", deploy_plan[2])
            blocked_deploy = post(full_admin, deploy_path, {})
            self.assertEqual(blocked_deploy[0], 200)
            self.assertEqual(sql(f"SELECT COUNT(*) FROM DeploymentReleases WHERE ProjectId='{wizard_id}'"), "0")
            self.assertEqual(request(full_admin, "/Users")[0], 200)
            self.assertEqual(request(full_admin, f"/Workspace/Details/{project_b}")[0], 200)
            environment_path = f"/Projects/EnvironmentVariables/{wizard_id}"
            environment_page = request(full_admin, environment_path)
            self.assertEqual(environment_page[0], 200)
            self.assertIn("Required runtime variables", environment_page[2])
            invalid_environment = post(full_admin, environment_path, {
                "ProjectId": wizard_id, "Changes": "API_KEY=private-smoke-value", "RequiredKeys": "BAD-NAME"})
            self.assertEqual(invalid_environment[0], 200)
            self.assertNotIn("private-smoke-value", invalid_environment[2])
            saved_environment = post(full_admin, environment_path, {
                "ProjectId": wizard_id, "Changes": "API_KEY=private-smoke-value", "RequiredKeys": "API_KEY, DATABASE_URL", "ApplyNow": "false"})
            self.assertEqual(saved_environment[0], 200)
            self.assertNotIn("private-smoke-value", saved_environment[2])
            self.assertIn("API_KEY", saved_environment[2])
            self.assertIn("Missing required environment variables: DATABASE_URL", request(full_admin, deploy_path)[2])
            self.assertEqual(sql(f"SELECT COUNT(*) FROM ProvisioningJobs WHERE ProjectId='{wizard_id}'"), "1", "Save for next deployment must not queue a background restart")
            automation_path = deploy_path + "/Automation"
            self.assertEqual(request(full_admin, automation_path, {"enabled": "true"})[0], 400, "Automation needs antiforgery")
            blocked_automation = post(full_admin, deploy_path, {"enabled": "true"}, submit_path=automation_path)
            self.assertEqual(blocked_automation[0], 200)
            self.assertEqual(sql(f"SELECT COUNT(*) FROM DeploymentCredentials WHERE ProjectId='{wizard_id}' AND Kind='deployment.auto'"), "0")
            applied_environment = post(full_admin, environment_path, {
                "ProjectId": wizard_id, "Changes": "DATABASE_URL=private-database-value", "RequiredKeys": "API_KEY, DATABASE_URL", "ApplyNow": "true"})
            self.assertEqual(applied_environment[0], 200)
            self.assertNotIn("private-database-value", applied_environment[2])
            self.assertIn("saved and applied", applied_environment[2])
            self.assertEqual(sql(f"SELECT COUNT(*) FROM ProvisioningJobs WHERE ProjectId='{wizard_id}' AND Status='Succeeded'"), "1")
            failed_release = str(uuid.uuid4())
            sql(f"INSERT INTO DeploymentReleases (Id,ProjectId,ReleaseId,CommitSha,Status,IsActive,CreatedAt) VALUES ('{failed_release}','{wizard_id}','smoke-failed','pending','Failed',0,SYSDATETIMEOFFSET());")
            log_path = deploy_path + f"/Logs/{failed_release}"
            self.assertEqual(request(full_admin, log_path)[0], 200)
            self.assertIn("Retry current branch", request(full_admin, log_path)[2])
            denied_log = request(member, log_path)
            self.assertTrue(denied_log[0] == 403 or "AccessDenied" in denied_log[1])
            retry_path = deploy_path + f"/Retry/{failed_release}"
            self.assertEqual(request(full_admin, retry_path, {})[0], 400)
            self.assertEqual(post(full_admin, log_path, {}, submit_path=retry_path)[0], 200)
            self.assertEqual(sql(f"SELECT COUNT(*) FROM DeploymentReleases WHERE ProjectId='{wizard_id}'"), "1", "Retry must pass fresh GitHub preflight")
            unknown_release = request(full_admin, deploy_path + f"/Logs/{uuid.uuid4()}")
            self.assertEqual(unknown_release[0], 404)
            full_id = sql(f"SELECT Id FROM AspNetUsers WHERE Email='{full_email}'")
            demoted = post(admin, f"/Users/Edit/{full_id}", {"Email": full_email, "Enabled": "true", "ProjectIds": [project_b]})
            self.assertTrue(demoted[1].endswith("/Users"))
            self.assertIn("/Login", request(full_admin, "/Users")[1], "Role change must invalidate old session")
            demoted_member = login(full_email, password)
            self.assertEqual(request(demoted_member, f"/Workspace/Details/{project_a}")[0], 404)
            user_id = sql(f"SELECT Id FROM AspNetUsers WHERE Email='{email}'")
            changed = post(admin, f"/Users/Edit/{user_id}", {"Email": email, "Enabled": "true", "ProjectIds": [project_b]})
            self.assertTrue(changed[1].endswith("/Users"))
            self.assertIn("/Login", request(member, "/Workspace")[1], "Access change must invalidate old session")
            member = login(email, password)
            self.assertEqual(request(member, f"/Workspace/Details/{project_a}")[0], 404)
            self.assertEqual(request(member, f"/Workspace/Details/{project_b}")[0], 200)
            disabled = post(admin, f"/Users/Edit/{user_id}", {"Email": email, "Enabled": "false"})
            self.assertTrue(disabled[1].endswith("/Users"))
            self.assertIn("/Login", request(member, "/Workspace")[1])
            self.assertIn("/Login", post(client(), "/Login", {"Input.Email": email, "Input.Password": password})[1])
            new_password = random_password()
            enabled = post(admin, f"/Users/Edit/{user_id}", {"Email": email, "Enabled": "true", "Password": new_password})
            self.assertTrue(enabled[1].endswith("/Users"))
            self.assertIn("/Login", post(client(), "/Login", {"Input.Email": email, "Input.Password": password})[1])
            unassigned = login(email, new_password)
            self.assertIn("No projects assigned", request(unassigned, "/Workspace")[2])
            self.assertEqual(request(unassigned, f"/Workspace/Details/{project_b}")[0], 404)
            admin_id = sql(f"SELECT Id FROM AspNetUsers WHERE Email='{credentials['Email']}'")
            own = post(admin, f"/Users/Edit/{admin_id}", {"Email": credentials["Email"], "Enabled": "false"})
            self.assertIn("cannot change your own access", own[2])
            # Delete only this test's own unprovisioned project through the real
            # restricted helper. Existing user projects are never touched.
            delete_path = f"/Projects/Delete/{wizard_id}"
            denied_delete = request(unassigned, delete_path, {})
            self.assertTrue(denied_delete[0] == 403 or "AccessDenied" in denied_delete[1])
            self.assertEqual(request(admin, delete_path, {})[0], 400)
            archives = Path('/srv/vps-panel/archives')
            before = set(archives.glob('*.zip'))
            deleted = post(admin, f"/Projects/Details/{wizard_id}", {}, submit_path=delete_path)
            self.assertTrue(deleted[1].endswith('/Projects'), "Project deletion should return to project list")
            self.assertEqual(sql(f"SELECT COUNT(*) FROM Projects WHERE Id='{wizard_id}'"), "0")
            self.assertEqual(sql(f"SELECT COUNT(*) FROM AspNetUserClaims WHERE ClaimType='panel:project-access' AND ClaimValue='{wizard_id}'"), "0")
            self.assertEqual(sql(f"SELECT COUNT(*) FROM DeploymentCredentials WHERE ProjectId='{wizard_id}'"), "0")
            created_archives = set(archives.glob('*.zip')) - before
            self.assertEqual(len(created_archives), 1, "Deletion must create a backup archive")
            archive = created_archives.pop()
            try:
                self.assertTrue(zipfile.is_zipfile(archive))
                with admin.open(base + '/Projects/DownloadArchive/' + archive.name, timeout=30) as response:
                    self.assertEqual(response.status, 200)
                    self.assertTrue(zipfile.is_zipfile(io.BytesIO(response.read())))
            finally:
                archive.unlink()
        finally:
            sql(f"DELETE FROM AspNetUsers WHERE Email IN ('{email}','{full_email}'); "
                f"DELETE FROM Projects WHERE Id IN ('{project_a}','{project_b}') OR [Key]='{wizard_key}';")

# Users and project access

Administrators can open **Administration → Users & access** (`/Users`) to create
accounts, reset passwords, enable/disable sign-in, and change access.

- **Full administrator access** grants all existing administrator capabilities,
  including every project, credentials, provisioning, backup/restore and user management.
- Without full access, select the projects the user may view. These accounts land
  on **My projects** (`/Workspace`) and can view assigned project components,
  recent health checks and project alerts. They cannot manage deployments, read
  credentials, view whole-server monitoring or access administrator endpoints.
- No project selection grants no project access. Projects added later are not
  automatically shared with restricted users.

New accounts are confirmed by the administrator; no email invitation is sent.
Provide the login email and initial password through a secure channel. Passwords
must follow the panel's Identity policy (at least 14 characters with uppercase,
lowercase, digit and symbol). Passwords are hashed by ASP.NET Core Identity.
An administrator can set a new password from the access form; leaving it empty
preserves the existing password. Account email is fixed after creation.

Saving access invalidates that user's existing sessions. Disabling an account
also blocks new sign-ins. Access changes and account creation produce audit
records without passwords. Administrators cannot change their own account using
this page, and access changes must preserve an enabled administrator.

The feature uses existing Identity roles, claims and lockout fields. Project
assignments are stored as `panel:project-access` claims and queried from the
database on every restricted project request. Unassigned project URLs return
404. Existing administrator-only controllers retain their authorization rules.
No database migration or new configuration is required.

Run the .NET authorization regression tests with the normal xUnit suite. The
additional HTTP smoke test is opt-in and targets only the local WSL setup:

```powershell
wsl -d Ubuntu-24.04 -u root -- env PANEL_ACCESS_SMOKE=1 python3 -m unittest discover -s /mnt/d/VPSPanel/tests -p test_user_access_http.py
```

It uses protected local credentials and creates/removes dedicated temporary
projects and users. Its deletion check requires the restricted local helper and
sudo rule: it deletes only the test's own project, verifies backup download and
removal of access grants, then removes that test archive. Do not run it on
production. The default Python suite skips this test.

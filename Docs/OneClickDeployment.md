<!-- Community change: generic deployment examples. -->
# DevOps handoff: one-click build and deployment

The DevOps team owns the live VPS upgrade. The instructions below target an
existing Debian/Ubuntu installation; they do not perform a remote upgrade.
Local WSL testing is separate from production acceptance.

For services that use a server-managed Compose file, see [Compose deployments](ComposeDeployment.md).

GitHub connection imports repository settings. It does not itself deploy code.
Open the project, choose **Deploy application**, review the managed workflow and
server requirements, then click **Deploy now**. The panel performs:

1. Targeted server setup for this project using the restricted root helper.
2. Creation/update of `.github/workflows/vps-panel-PROJECT_ID.yml` on the default
   branch and selected deployment branch. Unmanaged files are never overwritten.
3. A GitHub Actions workflow dispatch with a unique deployment request ID.
4. Polling of that request's build, verifying its exact commit SHA.
5. Download of its successful artifact through an outbound HTTPS connection.
6. Bounded extraction and activation by the root-owned helper. Application
   services run as project-specific unprivileged accounts.

The repository is built by GitHub Actions, not by the root helper. No FTP
credentials are supplied to GitHub for this transport. The legacy FTPS workflow
remains available. Builds start through **Deploy now** or the optional per-project
automatic deployment setting described below.

Progress is shown as DeployQueued, Preparing, Building, Downloading, Deploying,
Deployed or Failed. Release rows refresh while a deployment is pending. GitHub
Actions provides detailed build logs. A failed build does not replace the
current release. A failed application restart uses the deployment worker's
existing rollback behavior. Deployed confirms activation, not public DNS/TLS or
application endpoint health; check Monitoring separately.

## Docker build arguments

For a Docker project, enter public `KEY=value` lines under **Project settings →
Docker build arguments** for each component. These values are included in
managed and downloaded GitHub workflows. For SampleApp.UI, use build context `.`
and `apps/web/Dockerfile`, then set `NEXT_PUBLIC_API_URL=https://api.example.com`
in the build arguments and `HOSTNAME=0.0.0.0` in the runtime environment.

The VPS publishes regular Docker projects on loopback for Nginx. Docker
receives `HOSTNAME=0.0.0.0` by default, and an explicit runtime value overrides
it. Set the project service port to the HTTP port inside the image. Activation
checks that the published port answers HTTP before marking the deployment active.

## Deployment logs and retry

Click a release in **Deployments** to open its server events, GitHub job/step
status and selected job output. Completed jobs provide downloadable text;
refresh for updates while builds run. The panel reads the GitHub
[workflow jobs API](https://docs.github.com/en/rest/actions/workflow-jobs).
Each output is capped at 512 KiB; **Full logs on GitHub** opens the exact run.
Signed download URLs and tokens stay on the server. Output is Razor-escaped,
GitHub-masked and additionally redacted for known project runtime values, FTP
passwords and the current GitHub credentials. Keep secrets out of arbitrary
repository build output even with masking enabled.

Failed releases offer **Retry current branch**. This creates a new request for
the current project configuration and branch head, with fresh permission and
required-variable checks. It does not reactivate the failed artifact. A pending
deployment blocks duplicate requests. Older releases whose GitHub logs have
expired still show their recorded server events.

## Automatic deployment on new commits

Open **Deploy application**, review the selected repository/branch and click
**Enable automatic deployment**. It is disabled by default. Enabling records the
current commit as a baseline; use **Deploy now** to deploy existing code.

While `Deployment__Enabled=true`, the panel polls opted-in projects once per
minute. A changed branch head queues the normal deployment pipeline under the
enabling administrator's identity. No public webhook, webhook secret or extra
GitHub permission is needed, so this also works in WSL. This is polling-based
push detection, not immediate delivery of every push event. Multiple pushes
during an active build are combined into a later deployment of the latest head.
An already attempted SHA is not retried automatically, including a failed build;
use the retry action. Panel-created workflow commits matching a release SHA do
not cause a deployment loop.

Change the deployment branch under **Project settings → Deployment branch**.
The next manual deployment uses the saved branch. Changing branches disables
automatic deployment so an administrator can re-enable it for the new branch.
For FTPS deployment, download the updated CI/CD workflow and replace the file
in GitHub. The automatic deployment setting shows its last check and safe error
message. Revoked GitHub access, a
disabled/demoted administrator, missing required variables and installation
permissions block new requests. Disabling prevents future automatic requests;
already queued deployments continue. Run only one worker instance per database.
For a large number of projects, account for GitHub API rate limits and polling
latency; failed checks retry on the next cycle without advancing the baseline.

## Runtime environment variables

Use **Environment** on the project to add/update `KEY=value` lines, remove
explicit names, and list **Required runtime variables**. Existing values remain
masked and blank updates preserve them. Values and required-name configuration
are stored in the existing encrypted credential table; no migration is needed.

- **Save for next deployment** saves without queuing service restarts.
- **Save and apply** reconciles this project's server configuration and restarts
  existing services immediately, even with the bulk provisioning queue disabled.
  It uses the existing restricted helper and respects WSL loopback mode.
- Missing/whitespace-only required values block manual and automatic deployment
  and immediate apply. You can still save incomplete configuration to finish later.
- Edits are blocked during a pending deployment. An apply failure leaves the
  submitted values saved and records a failed setup job; correct and apply again.

Variables apply at runtime to ASP.NET Core, Node.js and Docker. They are not sent
to GitHub Actions. Configure frontend/build-time variables separately in Actions;
anything bundled into React/static output is public. Saving configuration does
not imply a new application release has been built or activated.

## GitHub App permissions

In GitHub App → Permissions & events, set repository **Contents**, **Workflows**
and **Actions** to **Read & write**. Save, approve the permission update for the
installation, then reconnect GitHub from the panel. Your GitHub account must
also have write access to the repository. Branch protection may prevent direct
workflow commits; the panel reports this instead of bypassing branch policy.

## Existing live VPS

For one GitHub App used by both WSL and the live panel, register both callback
URLs in the App settings. Keep localhost for WSL, add
`https://YOUR-LIVE-PANEL/GitHub/Callback`, and set the live server's
`GitHub__CallbackUrl` to that live URL. Authorize the connection separately on
each panel; do not copy the local database or Data Protection keys onto the VPS.

No database migration is required. Publish the full Linux application into a
staging folder first. On the existing VPS stop `vps-deployment-panel` before
replacing deployed assemblies. Preserve `/etc/vps-deployment-panel/panel.env`,
the database and the existing Data Protection keys. Install the complete publish
output using your normal deployment procedure, then from that publish folder:

```bash
sudo bash install-artifact-deployment.sh
sudo systemctl start vps-deployment-panel
```

The installer updates the helper, prepares `/var/lib/vps-panel/artifacts`, checks
the existing restricted sudo rule and sets `Deployment__Enabled=true` and
`Deployment__LocalOnly=false`. It preserves GitHub credentials and other secrets.
Custom installations can set `PANEL_SERVICE_USER` to their existing service user.
Required services remain Nginx, vsftpd and rsync; install Node.js or Docker only
when the selected application requires that runtime. Production HTTPS still
requires valid public DNS and Certbot prerequisites.

## Live upgrade runbook

### 1. Prepare the release

Build from the reviewed source revision and record its commit ID in the release
ticket. From the repository root:

```powershell
dotnet test tests/VpsDeploymentPanel.Tests
python -m unittest discover -s tests -p "test_*.py"
dotnet publish src/VpsDeploymentPanel.Web -c Release -r linux-x64 --self-contained false -o artifacts/panel-linux-x64
```

Use a clean publish output directory for each release. Transfer the **complete**
publish output, including `install-artifact-deployment.sh` and `vps-panel-helper`,
to a root-controlled staging directory on the VPS. Do not transfer local secrets,
WSL certificates, databases or Data Protection keys. The example below assumes
an x64 VPS; select the matching runtime identifier for other architectures.

### 2. Preflight and configuration

Confirm the actual installation paths and service account before using the
commands below. Defaults are:

| Item | Default |
| --- | --- |
| Service / account | `vps-deployment-panel` / `vpspanel` |
| Application | `/opt/vps-deployment-panel/app` |
| Protected configuration | `/etc/vps-deployment-panel/panel.env` |
| Data Protection keys | `/var/lib/vps-deployment-panel/dpkeys` |
| Privileged helper | `/usr/local/sbin/vps-panel-helper` |
| Artifact staging | `/var/lib/vps-panel/artifacts` |

```bash
sudo systemctl cat vps-deployment-panel
dotnet --list-runtimes
sudo nginx -t
sudo -u vpspanel sudo -n -l /usr/local/sbin/vps-panel-helper
```

The server needs the .NET 10 ASP.NET Core runtime, Python 3, sudo, Nginx,
vsftpd and rsync. Verify the existing panel can reach SQL Server. Install each
project's required runtime separately, such as Node.js or Docker. Allow outbound
HTTPS to GitHub/API endpoints and artifact storage under
`*.blob.core.windows.net` and `*.actions.githubusercontent.com`. Artifact delivery
does not require opening an inbound FTP port. Public sites need their own DNS,
HTTP/HTTPS routing and certificate prerequisites.

Use `sudoedit /etc/vps-deployment-panel/panel.env` to set these values without
putting secrets in shell history:

| Setting | Live value |
| --- | --- |
| `GitHub__ClientId` | GitHub App client ID |
| `GitHub__ClientSecret` | Newly generated production secret |
| `GitHub__AppSlug` | Slug of the GitHub App registered for this environment |
| `GitHub__CallbackUrl` | `https://YOUR-LIVE-PANEL/GitHub/Callback` |
| `Deployment__Enabled` | `true` (set by the upgrade installer) |
| `Deployment__LocalOnly` | `false` (set by the upgrade installer) |

Use a dedicated production GitHub App secret.
Keep the environment file root-owned and mode `0600`. Preserve the existing
connection string, credential encryption key and Data Protection key location.
The upgrade installer leaves `Provisioning__Enabled` unchanged: enabling the
artifact worker does not require enabling the bulk server setup queue.

Register the live callback in the GitHub App alongside the local callback.
Approve Contents, Workflows and Actions **Read & write** on the installation,
then connect GitHub independently on the live panel. A saved App permission
change alone is insufficient until the installation accepts it.

### 3. Back up and install

Schedule a maintenance window and let active deployments finish. Back up SQL
Server using the team's established backup procedure. Preserve the existing
Data Protection keys and encryption configuration in protected storage; losing
them can make saved GitHub tokens and project credentials unreadable.

The following Bash commands use the default installation. Replace `RELEASE_ID`
with a unique release identifier and upload the publish files into that staging
directory first. Use the same shell for the installation and rollback variables.
Ensure the backup directory does not already exist.

```bash
set -euo pipefail
panel_release_dir=/opt/vps-deployment-panel/staging/RELEASE_ID
panel_backup_dir=/var/backups/vps-panel/RELEASE_ID
test -f "$panel_release_dir/VpsDeploymentPanel.Web.dll"
test -f "$panel_release_dir/install-artifact-deployment.sh"
test -f "$panel_release_dir/vps-panel-helper"
sudo test ! -e "$panel_backup_dir"
sudo install -d -o root -g root -m 0700 "$panel_backup_dir"
sudo systemctl stop vps-deployment-panel
sudo cp -a /etc/vps-deployment-panel/panel.env "$panel_backup_dir/panel.env"
sudo cp -a /usr/local/sbin/vps-panel-helper "$panel_backup_dir/vps-panel-helper"
sudo mv /opt/vps-deployment-panel/app "$panel_backup_dir/app"
sudo install -d -o root -g root -m 0755 /opt/vps-deployment-panel/app
sudo cp -a "$panel_release_dir/." /opt/vps-deployment-panel/app/
sudo chown -R root:root /opt/vps-deployment-panel/app
sudo chmod -R go-w /opt/vps-deployment-panel/app
sudo bash /opt/vps-deployment-panel/app/install-artifact-deployment.sh
sudo systemctl start vps-deployment-panel
```

If any command fails after stopping the service, resolve it or use rollback
before returning the panel to users. The installer neither restarts the service
nor installs missing prerequisites. For a custom service account, invoke it as
`sudo env PANEL_SERVICE_USER=YOUR_ACCOUNT bash /path/to/install-artifact-deployment.sh`.
Its environment file path remains `/etc/vps-deployment-panel/panel.env`.
Keep the existing restricted helper sudo policy; do not grant general sudo.
No database migration is introduced by this feature.

### 4. Verify and accept

```bash
sudo systemctl is-active vps-deployment-panel
sudo journalctl -u vps-deployment-panel -n 100 --no-pager
curl --fail --show-error https://YOUR-LIVE-PANEL/healthz
sudo nginx -t
```

`/healthz` is a liveness check; it does not prove database access or successful
project deployment. Complete this acceptance checklist:

- Sign in, open existing projects, and verify full-access and project-restricted
  user permissions. Check Deployments and Domains & SSL tabs.
- Connect GitHub using the live callback; confirm the expected private/public
  repositories, branch picker and technology detection work.
- Use a disposable repository/project. Review **Deploy application** and approve
  **Deploy now**. Confirm setup progresses instead of remaining Queued.
- Confirm the managed workflow commit, unique Actions run, exact commit SHA,
  successful artifact and final Deployed release. Open the actual application
  URL and check Monitoring, DNS and TLS independently.
- Exercise a controlled failed build and confirm the previous working release
  remains available. Check helper/service logs for permission failures.
- Open release logs, select a job and verify its output and failure details.
  Retry a failed release; confirm it creates one new request for the current branch.
- Save a runtime variable without applying and confirm services do not restart.
  Apply it explicitly and verify runtime behavior. Mark a name required and
  confirm missing values block deployment without returning secret values.
- Enable automatic deployment on the disposable project's selected branch, push
  a new commit and allow a minute for detection. Confirm one build is queued;
  disable the setting after testing. Also verify that other branches do not deploy.
- Verify disposable-project deletion and its backup before removing test data.

Local validation completed: 70 xUnit tests, 9 Python helper tests, and a
disposable static-site artifact deployment through the real helper and Nginx.
The end-to-end local test simulated GitHub responses. A real GitHub Actions run
and live DNS/TLS acceptance remain DevOps checks; they have not been claimed as
completed by the local test.

Record the source revision, backup location, runtime version, Actions run URL,
deployed SHA, application URL, acceptance results and operator in the release
ticket. Do not include secrets or signed artifact download URLs.

To repeat the opt-in local integration checks on the documented WSL environment:

```bash
# WSL root, from the repository root; creates and removes disposable fixtures.
PANEL_ACCESS_SMOKE=1 python3 -m unittest discover -s tests -p test_user_access_http.py -v
PANEL_DEPLOYMENT_SMOKE=1 python3 tests/run_local_deployment_smoke.py
```

The second runner stops `vps-panel-wsl` during the fixture deployment to prevent
the real worker from claiming mocked requests, and restores the service's prior
running state in `finally`. It requires local-only configuration, mocks only
GitHub, and exercises real SQL Server, the restricted helper and Nginx. Never run
these fixture tests against production.

### 5. Roll back the panel upgrade

Use the backup from this release, after confirming its paths. If opening a new
shell, set `panel_backup_dir` again to the actual protected backup directory.
Disable per-project automatic deployment and finish active requests first.
These commands retain the unsuccessful application directory for inspection:

```bash
sudo test -d "$panel_backup_dir/app"
sudo test -f "$panel_backup_dir/panel.env"
sudo test -f "$panel_backup_dir/vps-panel-helper"
sudo test ! -e "$panel_backup_dir/failed-app"
sudo systemctl stop vps-deployment-panel
sudo mv /opt/vps-deployment-panel/app "$panel_backup_dir/failed-app"
sudo cp -a "$panel_backup_dir/app" /opt/vps-deployment-panel/app
sudo cp -a "$panel_backup_dir/panel.env" /etc/vps-deployment-panel/panel.env
sudo cp -a "$panel_backup_dir/vps-panel-helper" /usr/local/sbin/vps-panel-helper
sudo systemctl start vps-deployment-panel
sudo journalctl -u vps-deployment-panel -n 100 --no-pager
```

Recheck login, existing projects and the application endpoints. This restores
panel binaries, helper and configuration. It does not revert workflow commits
or project releases created during acceptance. Review any pending deployment
requests before re-enabling the artifact worker. Preserve the database and keys;
do not restore an old database merely to roll back binaries when no migration
was applied. Follow the team's separate data recovery procedure if data recovery
is actually required.

## Local WSL

The local installer is `scripts/install-local-deployment.sh`. It supports only
the documented WSL environment, installs Nginx/vsftpd/rsync, binds local HTTP/FTP
to loopback, and sets `Deployment__Enabled=true`, `Deployment__LocalOnly=true`.
After installing the current publish output, restart `vps-panel-wsl`.
Local previews use `http://PROJECT_KEY.localhost`. Local deployment skips public
certificate issuance while preserving the project's production HTTPS setting.
It does not enable the bulk provisioning queue or deploy unrelated queued
projects. Server setup occurs for the project explicitly selected for deployment.

## Limits and operations

This worker targets one panel instance. Do not run the artifact deployment
worker on multiple instances against the same database until distributed
claiming/locking is implemented. Deployment mutations share the existing panel
operation gate with deletion and backup/restore. Requests use existing release
and history tables; actor access is checked before processing each stage.

Downloads default to 2000 MiB per artifact. Administrators can choose 16–2000
MiB in **Settings**. The download and restricted helper enforce the same saved
limit. Extraction allows twice the download limit, with an overall minimum of
512 MiB for regular projects and 1024 MiB per image for Compose. Archives can
contain up to 20,000 entries. The helper rejects symlinks, device entries,
traversal, duplicate paths and encrypted archives. Staged downloads are
removed after activation/failure. The root helper accepts only canonical request
IDs and commit SHAs, reads a no-follow file owned by the invoking panel account,
and extracts into a root-owned project directory before activation.

Builds have a 30-minute GitHub timeout and a 45-minute panel deadline. If the
panel stops after dispatching, it resumes polling by the unique request ID.
An interrupted dispatch without a matching run times out safely; retry from
Deploy application. GitHub App tokens and signed storage URLs are not written
into workflows, browser responses or automatic HTTP client request logs.

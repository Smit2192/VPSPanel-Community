<p align="center">
  <img src="Docs/assets/vpspanel-banner.svg" alt="VPSPanel Community — deploy from GitHub, operate on Linux" width="100%">
</p>

# VPSPanel Community

**Deploy from GitHub to a Linux VPS and monitor the result from one self-hosted dashboard.**

[![Community checks](https://github.com/Smit2192/VPSPanel-Community/actions/workflows/checks.yml/badge.svg)](https://github.com/Smit2192/VPSPanel-Community/actions/workflows/checks.yml) · [Apache 2.0](LICENSE) · **Preview** · .NET 10 · SQL Server

[Documentation](Docs/README.md) · [Try the walkthrough](#one-minute-tour) · [Install](#install-from-source) · [Roadmap](ROADMAP.md) · [Contribute](CONTRIBUTING.md) · [Report a problem](https://github.com/Smit2192/VPSPanel-Community/issues/new/choose)

> **Community preview:** evaluate on an isolated Debian or Ubuntu VM first. Review the [security policy](SECURITY.md), [verification status](#verification-status), and [roadmap](ROADMAP.md) before considering production use.

## One-minute tour

Follow a fictional deployment of **Orchard API**. Expand each step to see what to check. This example uses sample data and makes no changes to a server.

<details>
<summary>01 · Configure the project</summary>

Choose a repository and branch in the [project wizard](Docs/ProjectWizard.md). Give the API its own service name, route and port. For this example the public health URL is `https://api.example.org/health`.

</details>

<details>
<summary>02 · Follow a deployment</summary>

Review the workflow in the project’s CI/CD page. With the [GitHub integration](Docs/GitHubIntegration.md) configured, **Deploy application** starts a build. Follow the artifact from Actions to activation in the [deployment guide](Docs/OneClickDeployment.md).

</details>

<details>
<summary>03 · Investigate a failed health check</summary>

Suppose the build passes but the API returns HTTP 503. Open project monitoring, compare the deployment time with the first failed probe, then inspect the service logs if the collector is installed. The panel’s own `/healthz` only checks panel liveness.

</details>

**New here?** [Pick a beginner task](https://github.com/Smit2192/VPSPanel-Community/issues?q=is%3Aopen+label%3A%22good+first+issue%22) or tell us which setup step was unclear. No VPS is needed for documentation contributions.

[Operations](Docs/ProductionOperations.md) · [Backup and recovery](Docs/BackupAndNotifications.md) · [Preview notes](CHANGELOG.md)

## Install from source

Use a disposable Debian or Ubuntu x64 VM first. Install the .NET 10 SDK and sudo, and prepare a reachable SQL Server database with migration permissions. Back up any existing database and host configuration. Review the installer before running it. From the unpacked project directory as a regular user, run

```bash
bash install.sh
```

This builds in a temporary directory. Type `INSTALL` to start system changes. Have your SQL connection string, first admin email, unique password, public IPv4 address and TLS choice ready. The installer can change Nginx, FTP, Docker and systemd configuration. Never commit generated credentials or the panel environment file.

## Verify changes

Run `dotnet test tests/VpsDeploymentPanel.Tests` and check the build workflow. On Linux with user namespaces enabled, run helper tests in an isolated UID namespace so ownership checks see UID 0 without granting host root.

```bash
unshare -Ur python3 -B -m unittest discover -s tests -p 'test_*.py'
```

## Community changes

This distribution retains the original license and attribution. It adds a staged installation wrapper and build checks, removes local profile details, substitutes generic deployment examples and hides SQL connection input. See [contributor guidance](AGENTS.md).

## Project overview

A .NET 10 ASP.NET Core MVC application for configuring isolated VPS deployments. It includes administrator authentication, SQL Server-backed project/component records, a provisioning queue, a generated GitHub Actions workflow for users to download, and an initial monitoring foundation with Linux host metrics, HTTPS health checks, alert records, and monitoring pages. Project provisioning now uses an optional root-owned Linux helper; the restricted monitoring collector remains a separate deployment task.

## Architecture and trust boundary

```text
Browser --HTTPS/Identity/antiforgery--> MVC panel (unprivileged account)
                                             | SQL Server / EF Core
                                             | validation + durable queue
                                             | structured request DTO only
                                             v
                             root-owned fixed-operation helper (scripts/vps-panel-helper)
```

The MVC process must never run as root. Provisioning requests use a fixed-operation DTO and are sent through stdin to a separately installed root-owned helper via a single sudo rule. The helper validates every field and never accepts shell text. Monitoring reads fixed Linux procfs/sysfs counters in the unprivileged process and probes only configured public project health endpoints; it does not run server commands.

`DeploymentProject` owns one or two `DeploymentComponent` records. Each component has its own source and output paths, project file, fixed technology-specific build/test behavior, package manager, destination, route, port, service name, and HTTPS health URL. Additional records define deployment configuration, domains, releases, history, encrypted credential envelopes, SSL status, audit events, and provisioning jobs. Credential rows contain only AES-GCM ciphertext, nonce, authentication tag, and key ID. The 256-bit encryption key is supplied through a protected environment variable.

## Local setup

Requirements: .NET 10 SDK and a SQL Server instance reachable by the application.

1. Create a SQL Server database and a least-privilege login/user. Set `ConnectionStrings__DefaultConnection`, for example `Server=localhost;Database=vps_deployment_panel;User Id=panel_app;Password=...;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True`. `TrustServerCertificate=True` is for local development only; use a valid SQL Server TLS certificate in production. Never commit credentials.
2. Restore, run tests, and build from the repository root:

   ```powershell
   dotnet restore .\VpsDeploymentPanel.slnx
   dotnet test .\VpsDeploymentPanel.slnx --no-restore
   dotnet build .\VpsDeploymentPanel.slnx --no-restore
   ```

3. Install the EF CLI with `dotnet tool install --global dotnet-ef --version 10.0.9`. Apply the SQL Server baseline with `dotnet ef database update --project .\src\VpsDeploymentPanel.Web`. `Database__ApplyMigrationsOnStartup=true` can apply migrations at startup when that matches the deployment process; the login then needs schema creation rights. Regenerate the EF model snapshot with the SQL Server provider before authoring later migrations.
4. For local initial administrator bootstrap, store `PANEL_BOOTSTRAP_ADMIN_EMAIL` and a unique `PANEL_BOOTSTRAP_ADMIN_PASSWORD` with `dotnet user-secrets set` from `src/VpsDeploymentPanel.Web`. The password must be at least 14 characters and include an uppercase letter, lowercase letter, digit, and non-alphanumeric character. Start the app after applying migrations, then remove both secrets with `dotnet user-secrets remove`. In production, provide them through the deployment secret store and remove them after bootstrap. Startup reports Identity validation codes and descriptions if account creation fails. Public registration is disabled. Project management requires the `Administrators` role.
5. Run `dotnet run --project .\src\VpsDeploymentPanel.Web`. Set `AllowedHosts` for the panel's public hostname and restrict access to a VPN/private network or allowlisted reverse proxy. `/healthz` is an unauthenticated liveness endpoint and does not check SQL Server or provisioning health.

The app uses Identity lockout, a 30-minute secure/HttpOnly/SameSite cookie, and antiforgery-protected project creation. Identity supports authenticator-based MFA, but an MFA enrollment policy and audited role management remain to be added. Persist and encrypt ASP.NET Core Data Protection keys before using multiple instances.

## Screens

**Deploy application** now prepares the project, starts a managed GitHub Actions
build and pulls its successful artifact into the restricted activation helper.
See the [DevOps deployment handoff](Docs/OneClickDeployment.md) for live VPS upgrade commands, GitHub configuration, acceptance checks, rollback and WSL setup.

- `/GitHub`: per-administrator GitHub connection and setup instructions. The New project wizard can list permitted repositories/branches and suggest application settings. See [GitHub App setup](Docs/GitHubIntegration.md).

Project creation uses a five-step technology-aware wizard. See [project setup](Docs/ProjectWizard.md) for presets, defaults and access sharing.

- `/Users`: administrator-only account creation, password reset and full/project-scoped access management. Restricted users use `/Workspace` to view assigned projects. See [user access](Docs/UserAccess.md).

- `/Projects`: administrator-only project list.
- `/Projects/Create`: basic configuration and one/two independently specified components. Submission stores the project, a safe audit event, and a queued job.
- `/Projects/Details/{id}`: component settings and recent queue status.
- `/Monitoring/System`: whole-host resource cards and bounded historical charts.
- `/Monitoring/Projects/{id}`: per-project component health, SSL state, service collector status, alerts, and deployment events.
- `/Monitoring/Projects/{id}/Logs`: project-scoped SSE log viewer; it reports unavailable until the restricted log collector is installed.
- `/Monitoring/Alerts` and `/Monitoring/Settings`: alert acknowledgement and collection/threshold/retention settings.
- `Docs/MonitoringApi.openapi.yaml`: authorized monitoring API contract; `Docs/Monitoring.md` and `Docs/MonitoringCollectorContract.md`: collector and security boundaries.
- `/Projects/CiCd/{id}`: workflow preview and required GitHub variables/secrets; download uses `/Projects/DownloadWorkflow/{id}`.

The generated workflow uses configured component paths, builds the selected technologies, stages the app files, and uploads them to `/incoming/app/` over FTP. It then writes the commit SHA to `/incoming/deploy-id.txt`; the marker upload runs after the app upload. Configure `FTP_SERVER` and `FTP_PORT` as repository variables and `FTP_USERNAME` and `FTP_PASSWORD` as environment secrets. Each project gets a separate generated login, shown on its administrator-only FTP credentials page. Never put secret values in the workflow. FTP does not encrypt credentials in transit; use a private network or change the workflow and server to FTPS before exposing the port publicly.

Provisioning jobs remain queued until `Provisioning__Enabled=true` and the root helper is installed with the documented sudo rule. The helper configures a project-scoped vsftpd user and deployment watcher, creates an Nginx HTTP site, and installs ASP.NET Core systemd units. HTTPS certificate issuance is not automated yet.


## Project provisioning helper

The panel generates one unique Linux FTP login per project and stores its username and password encrypted in `DeploymentCredentials`. Set these production environment values before creating projects:

- `PANEL_CREDENTIAL_ENCRYPTION_KEY`: base64 value decoding to exactly 32 random bytes. Generate with `openssl rand -base64 32` and keep it in the deployment secret manager. Keep the same key available to all panel instances. Back it up securely; existing credentials cannot be revealed or sent to the VPS without it.
- `PANEL_CREDENTIAL_ENCRYPTION_KEY_ID`: optional key label, default `env-v1`. Changing keys requires re-encrypting existing rows before replacing the old key.
- `Provisioning__Enabled=true`: enables the SQL-backed provisioning queue worker.
- `Provisioning__HelperPath=/usr/local/sbin/vps-panel-helper`: fixed helper path allowed by sudoers.

Install `scripts/vps-panel-helper` on the Ubuntu VPS as `/usr/local/sbin/vps-panel-helper`, owned by `root:root` with mode `0750`. Add one exact sudoers command for the unprivileged panel service user, for example `panel-web ALL=(root) NOPASSWD: /usr/local/sbin/vps-panel-helper`, using `visudo`. The helper receives structured JSON on stdin; it does not accept command arguments. Never run the MVC app as root or give it a general sudo rule.

The panel service uses `ProtectSystem=false` because its sudo-launched helper inherits the service filesystem namespace and must update `/etc`, `/srv`, `/usr/local/lib`, and `/var/log`. `ProtectSystem=strict` prevents provisioning and can also prevent creation of the helper error log, even when sudo succeeds. Keep the panel running as its unprivileged service user with only the exact helper sudo rule. A separate privileged service would be needed to isolate helper writes from a read-only panel namespace.

The VPS must have vsftpd, Nginx, rsync, systemd, the `www-data` group, and the .NET runtime installed. The helper requires `local_enable=YES` and `write_enable=YES` in `/etc/vsftpd.conf`; it adds a per-user configuration directory and creates chrooted, non-shell FTP accounts. It expects Ubuntu's `/etc/nginx/sites-available` and `/etc/nginx/sites-enabled` layout. After installing the helper, enable the provisioning worker and restart the panel. New project jobs then create the FTP account, deployment path watcher, Nginx site, and application service. A first app deploy is required before its systemd service starts.

The helper configures per-domain TLS with Certbot. Point each domain to this VPS and keep the ACME challenge reachable on port 80. Generated workflows can use FTPS staging or GitHub artifacts, and PHP projects require PHP-FPM on the VPS.
## Security and operations

- Run the web app under its own unprivileged Linux service account. Do not grant it sudo or root SSH/FTP credentials.
- The helper accepts one structured request through stdin and runs only fixed, validated operations. Keep its binary and sudoers entry root-owned and narrow; do not execute user input as shell text.
- Keep SQL Server, bootstrap, FTP, GitHub, and encryption keys in a secret manager or protected environment variables. Redact them from logs.
- Add deployment state-transition and helper invocation and provisioning integration tests before enabling server operations. Current unit tests cover project validation and workflow generation.
- Confirm DNS ownership before issuing certificates and validate Nginx with `nginx -t` before a targeted reload.

## Verification status

The migrations target SQL Server and the latest model snapshot matches the current model. The monitoring collector has been compiled but not run on an Ubuntu VPS or against a live SQL Server. PostgreSQL storage is not configured in this repository; the monitoring tables use its existing SQL Server provider.

## Install the panel on a fresh VPS

Publish the web project for Linux, upload the complete publish folder to a Debian or Ubuntu VPS, then run `sudo bash install-panel.sh` from that folder. The installer asks for the SQL Server connection string, initial administrator email and password, and the public IPv4 address. It installs Nginx, vsftpd and required runtime packages, creates a systemd service, configures Nginx as the default site, and stores secrets in `/etc/vps-deployment-panel/panel.env`. Choose a self-signed certificate, a Let’s Encrypt domain certificate, or a short-lived Let’s Encrypt IP certificate for the panel. Keep a copy of `panel.env` and its encryption key when updating or restoring the database.

In Visual Studio publish settings, select Linux x64 and .NET 10 framework-dependent. Upload every published file, including `install-panel.sh` and `vps-panel-helper`, then run the installer as root. On installation and upgrade, it applies SQL Server migrations from the staged release before replacing the live assemblies. It uses the connection in `panel.env`, and the database login needs permission to apply schema changes.

See [Project identity and domains](Docs/ProjectIdentityAndDomains.md) for deployment reconfiguration and the SSL Manager. The imported feature copy includes its [Apache 2.0 license](Docs/ImportedFeatures.LICENSE).

Project environment variables can be added during project creation or managed from its details page. Values are AES-GCM encrypted in SQL Server, masked in the UI, and installed into root-only runtime configuration for ASP.NET Core, Node.js and Docker. Save for the next deployment, or choose Save and apply to reconcile configuration and restart existing services immediately. Required variable names block deployment until their values are present. See the [DevOps handoff](Docs/OneClickDeployment.md) for deployment logs, retry and optional automatic deployment on branch changes.


### Docker components

A Docker component uses the configured source folder as its build context and the project-file field as a Dockerfile path relative to that context. GitHub Actions builds the image, saves it as a tar archive, and uploads it through the project's FTP staging workflow. The VPS loads the image into Docker and runs it as a systemd-managed container, bound only to `127.0.0.1` on the configured port; Nginx proxies the component route. The image must listen on `0.0.0.0` inside the container on that same port. Set the component environment variables in the project settings. The installer installs and enables Docker Engine. Image archives are retained with deployment releases for rollback, so allow disk space for Docker layers and release archives.

## Email, backup and recovery

Email notification configuration, encrypted panel backup/restore, and Linux root-filesystem export are available under Administration. See [the installation and recovery guide](Docs/BackupAndNotifications.md) for scope, setup and recovery instructions. The light workspace theme is inspired by Mantis and uses local Bootstrap components.

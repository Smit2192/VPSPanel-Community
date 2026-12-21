<!-- Community change: generic deployment examples. -->
# Deploy a Docker Compose stack from VPS Panel

## Build both images in GitHub Actions

Open **Compose deployments → New Compose stack**. Add the API and web
repositories and select their branches. Connect both repositories to the
panel's GitHub App as for regular Docker deployments. The panel installs a
build workflow in each repository and loads the two resulting Docker image
artifacts on the VPS. It generates the Compose and Nginx configuration from the
stack settings.

Use a distinct domain and VPS port for each service. Enter the port that the
application listens on inside the container separately. Each app must listen
on all container interfaces. The panel binds the published ports to VPS loopback
and configures HTTPS after the readiness checks. Point both DNS records to the
VPS using your DNS provider. The panel and its bundled helper must be updated
and deployment enabled on the VPS.

Use **Detect application → Apply settings** under each repository and branch
to fill its build context and Dockerfile path. The panel also suggests the
container port when the Dockerfile declares a single numeric TCP port in its
final stage. Review the suggestions before saving.

### SampleApp settings

| Setting | API | Web |
|---|---|---|
| GitHub repository | `https://github.com/example-org/SampleApp.API` | `https://github.com/example-org/SampleApp.UI` |
| Branch | `master` | `master` |
| Domain | `api.example.com` | `app.example.com` |
| VPS port | `5481` | `3481` |
| Dockerfile from repository root | `deploy/production/api.Dockerfile` | `apps/web/Dockerfile` |
| Readiness path | `/health/ready` with JSON status `healthy` | `/login` with HTTP 200 |

Use each service's `build.context` in SampleApp's production Compose file and
enter the Dockerfile path relative to that context. Copy any `build.target` or
public build arguments, including the UI's public settings. Use the container
ports from the production file. If the API is configured to bind to loopback,
set `ASPNETCORE_URLS=http://0.0.0.0:5481` in its runtime environment. Set the UI's
host binding to `0.0.0.0` if its Dockerfile or environment overrides it.

For a fresh SampleApp deployment, enter `sampleapp` as the new PostgreSQL 18 database
and `deploy/postgres/bootstrap.sql` as the bootstrap SQL path. This creates a
private PostgreSQL container with persistent storage and separate application
and migration roles. The database does not publish a VPS port. Enter the API's
uploads and log **container paths** from its production volume mappings and
set the volume owner to `1654`.

Use the variable names in `api.env.example` and `migrate.env.example` in the
respective environment boxes. In each connection string, use `{{db_host}}`,
`{{db_name}}`, `{{db_user}}`, and `{{db_password}}`. The panel supplies
`sampleapp_app` to the API and `sampleapp_deploy` to the migration. Add
`Auth__SigningKey={{signing_key}}` to both environments. SampleApp initializes
JWT authentication before executing the migration command. Both environments
can use `Secrets__MasterKey={{master_key}}` when required. The panel generates
the keys when you save the stack. Set SMTP and other application-specific
settings in the API box. Runtime values are stored encrypted and stay out of
the generated GitHub workflows.

Copy the migration and optional `console-setup` command and entrypoint from
SampleApp's existing Compose file into the respective task fields as JSON arrays.
The tasks run inside the built API image. Put the console credentials in the
first-time setup environment. Click **Save stack → Build and deploy**. The
panel waits for both verified builds, backs up the managed database and uploads,
runs the migration, starts both containers, checks readiness, runs the
configured first-time setup, and reconciles the domains. Inspect the stage on
the stack card. The VPS keeps the latest 14 pre-deploy snapshots for the stack.

A new managed stack creates its own database and volumes. For an existing
installation, plan the cutover so the VPS ports and Nginx hostnames are
available and account for existing database and upload data before using this
flow. The two Dockerfile paths are visible in the SampleApp repositories. Use the
private production config to confirm the build contexts, task commands, and
volume paths.

To remove a managed stack, open **Compose deployments → Delete stack** and
confirm. The panel removes the containers, the stack network, and its Nginx
routes. Docker keeps the data volumes. The VPS archives the deployed
configuration and snapshots in a root-only directory at
`/srv/vps-panel/managed-compose/.archive/`.

## Deploy with a server profile

The **Compose deployments** page starts and tracks a server-managed rollout. An
administrator clicks **Deploy** for the stack. The VPS updates its configured
repositories, builds the images, runs the backup and migration when configured,
starts the services, and checks readiness. The deployment continues in systemd
when the browser or panel closes.

## Set up SampleApp once on the VPS

1. Update the panel and its installed `vps-panel-helper`. Enable
   `Deployment__Enabled=true` using the existing deployment setup. Docker
   Engine and Docker Compose must be installed on the VPS.
2. Use the SampleApp runbook to prepare the read-only GitHub deploy keys,
   PostgreSQL 18 and its roles, the root-owned runtime and migration env files,
   persistent directories, and the Nginx/TLS configuration. Check out
   `SampleApp.API` and `SampleApp.UI` under `/opt/sampleapp` on their approved
   production branches. They must be clean, root-owned working trees. Verify
   GitHub's SSH host key on the VPS so the noninteractive deploy can fetch.
3. Configure the stack under `/etc/vps-panel/compose.d/sampleapp`. Copy the reviewed
   production Compose manifest and backup script from the API checkout to that
   directory. The server profile controls Docker privileges and backup execution.
   Keep these files and all Compose imports root-owned and independent of the
   fetched application trees. The runner uses the original production directory
   to resolve repository build paths. If the backup script uses its own location
   to find resources, update that path in the installed copy.

   ```sh
   install -d -o root -g root -m 0700 /etc/vps-panel/compose.d/sampleapp
   install -o root -g root -m 0600 /opt/sampleapp/SampleApp.API/deploy/production/compose.yaml \
     /etc/vps-panel/compose.d/sampleapp/compose.yaml
   install -o root -g root -m 0600 /opt/sampleapp/SampleApp.API/deploy/production/backup.sh \
     /etc/vps-panel/compose.d/sampleapp/backup.sh
   ```

4. Create `/etc/vps-panel/compose.d/sampleapp/settings.json` as root with mode 0600.
   Give each profile its own Compose project name. For an existing stack, use
   the name it already runs under.
   `production` is the directory-derived name in this example. Check the actual
   name with `docker compose ls` or the production manifest's `name` field.

   ```json
   {
     "name": "SampleApp",
     "projectDirectory": "/opt/sampleapp/SampleApp.API/deploy/production",
     "projectName": "production",
     "repositories": [
       { "path": "/opt/sampleapp/SampleApp.API", "branch": "master" },
       { "path": "/opt/sampleapp/SampleApp.UI", "branch": "master" }
     ],
     "services": ["api", "web"],
     "migrationService": "migrate",
     "healthChecks": [
       { "port": 5481, "path": "/health/ready", "jsonStatus": "healthy" },
       { "port": 3481, "path": "/login" }
     ]
   }
   ```

   If the manifest uses Compose variable interpolation, put the values in
   a root-owned `build.env` beside the manifest. The manifest still supplies
   the existing service-level `env_file`, host networking, build arguments and
   mounts. The browser receives the deployment status and service names.

5. Open **Compose deployments → SampleApp → Deploy SampleApp**. On the first
   deployment, run the runbook's `console-setup` after the API is ready and
   complete the public HTTPS checks. Configure the runbook's nightly backup job
   and restore drill separately. Existing Sites can monitor both public URLs.

## Deployment status and failures

The page shows the current stage and the most recent result. Deployment requires
each configured loopback check to return HTTP 200. A configured JSON status must
also match the response's top-level `status` value. If the backup or migration
command fails, the rollout stops before starting the new containers. After an
attempted migration, check the schema state before deciding whether to roll back.

The failure card gives the VPS journal unit. Inspect it on the VPS with
`journalctl -u <unit> --no-pager`. The panel can start a new deployment after the
failure is resolved. Each deployment fetches the approved branches and requires
a clean, fast-forwardable checkout. Changes to the production Compose manifest
or backup logic require refreshing the root-owned copies above.

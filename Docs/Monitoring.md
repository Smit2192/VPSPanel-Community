# Monitoring implementation notes

The monitoring UI and persistence layer use the application's existing SQL Server provider. The current project has no PostgreSQL provider or PostgreSQL baseline; this change does not silently switch the deployment database.

## Collection and safety

- The background worker samples host metrics on a configurable cadence and retains metric and health history according to the configured retention period.
- The host reader is Linux-only. It reads fixed `/proc` and `/sys` counters and the root filesystem through `DriveInfo`; it runs in the unprivileged web process and never starts a command or reads project files.
- CPU, memory, root filesystem, disk counters, network counters, uptime, and load averages are whole-host measurements. Per-project process metrics are not inferred from them.
- Configured component health URLs must use HTTPS on the project's domain or API subdomain and standard port 443. Redirects are disabled, DNS results are checked against non-public address ranges, and the connection is pinned to an approved address.
- Health checks, alert state, acknowledgements, recovery events, and monitoring settings are stored in the database. History cleanup runs daily.
- Monitoring API and MVC routes require the `Administrators` role. API JSON routes return 401/403 instead of login redirects; monitoring APIs are rate-limited, and log-stream concurrency is capped.

## Collector-dependent capabilities

The current repository has no Ubuntu systemd/journal/Nginx/PHP-FPM helper or log reader. Service state, per-project process metrics, and actual logs are shown as unavailable until that restricted collector is installed and connected. The SSE route is bounded and project-authorized, but currently reports collector unavailability and keep-alives; it does not return host files or delete logs.

## Routes and schema

`MonitoringApi.openapi.yaml` documents the browser-facing administrator API. Apply the checked-in EF migrations before opening the monitoring pages. The latest snapshot matches the SQL Server model.

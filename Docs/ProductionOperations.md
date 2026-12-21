# Production panel operations

## Release update

Publish the .NET application to a staging directory. Back up the current application, `/etc/vps-deployment-panel/panel.env`, and `/usr/local/sbin/vps-panel-helper`. Stop `vps-deployment-panel` before replacing assemblies, then start it and check `systemctl is-active vps-deployment-panel` and the local HTTP login redirect. Keep the previous application directory for rollback.

The privileged helper must remain root owned, mode `0750`, and executable only through the existing restricted sudo rule for `vpspanel`. Run `python3 -m py_compile` on a staged helper before installation.

## Domains and certificates

Project Overview and Domains & SSL perform a short, certificate-validating HTTPS probe against local Nginx on port 443 using the configured hostname as SNI. This reports the certificate actually served by the VPS and its expiry; it does not prove public DNS reachability. Overview labels disk usage as VPS-wide, while CPU and memory readings are from recent project process metrics. A missing or stale metric is displayed as unavailable, not as zero.
Project Overview also reads the active release's project disk usage through the restricted helper. The rollback action accepts only a retained, root-owned release for the same trusted Nginx project identity, switches the current symlink under a lock, restarts project services, and restores the previous symlink if activation fails. It cannot roll back to a release that has already been pruned.

Each HTTPS-enabled project domain has its own Nginx `server_name` and matching Let's Encrypt certificate. The panel's default Nginx host returns HTTP 421 for unrelated hostnames. During first issuance, the HTTP host serves only the Certbot challenge and a maintenance response; it never proxies the application over HTTP. Keep port 80 and the Certbot challenge path reachable during issuance. A failed manual renewal restores the previous Nginx configuration. The project HTTPS host sends HSTS and respects the domain?s HTTP redirect setting.

Project Nginx sites serve `/var/www/vps-panel/maintenance.html` when their app is unavailable. The helper generates this behavior for future project setups. Certbot's deploy hook runs `nginx -t` and reloads Nginx after renewal.

The installer can configure the panel's IP URL with a short-lived Let's Encrypt IP certificate at `/etc/letsencrypt/live/vps-panel-ip/`, issued with `/opt/vps-panel-certbot/bin/certbot` and the `shortlived` profile. HTTP redirects to HTTPS; the panel emits HSTS after processing forwarded HTTPS headers. The `vps-panel-certbot-renew.timer` checks twice daily and renews all certificates. Its Certbot venv includes the Nginx plugin for legacy Nginx-authenticated certificates. The renewal deploy hook reloads Nginx. For a panel already serving a Let?s Encrypt IP certificate, the activation helper is `scripts/activate-panel-ip-cert.sh`; it backs up the previous Nginx vhost before changing certificate paths. Verify renewal after changing DNS or Nginx with `/opt/vps-panel-certbot/bin/certbot renew --dry-run --non-interactive` and check `systemctl status vps-panel-certbot-renew.timer`.

Certificates cannot be guaranteed forever: renewal requires valid DNS, reachable challenge endpoints, and a working certificate authority. The short-lived IP certificate particularly depends on the twice-daily timer; monitor failures in `journalctl -u vps-panel-certbot-renew.service`.


## Databases

The Databases menu lists MSSQL, PostgreSQL, and MySQL separately. Database creation accepts an optional project and name (3–60 letters, digits, or underscores, starting with a letter). With no project selected, the database is server-level and appears as `Server` in the managed list. Leaving the name blank generates one. The privileged helper validates the name again before using it in SQL. Each creation generates a distinct application login. Server-level credentials are encrypted in the panel credential store under its reserved global identity. Existing databases are inventoried without attaching them to projects. MSSQL inventory can use the panel's existing local SQL login when no administrator credential is provided; creating a new MSSQL database still requires an administrator credential if the panel did not install that engine.

The Databases page offers Local only, one public IP, and Anywhere access for panel-created databases. The privileged helper stores policy in root-only `/etc/vps-panel-db/access-policies.json`, updates UFW, adds PostgreSQL `pg_hba.conf` rules for the selected database/user, and manages MySQL host-specific application users. MySQL listens on loopback again when no managed database needs remote access. Local only is the default.

MSSQL network access is instance-wide: opening port 1433 for one managed database also makes other SQL logins reachable at the network layer. SQL permissions still govern which databases those logins can read. The UI warns before making this change. Prefer fixed IP over Anywhere, and configure a trusted SQL Server TLS certificate before remote production use. Back up the firewall rules before modifying existing installations and verify access from an external client.

# Project HTTPS with Certbot

Select Enable HTTPS with Certbot in Create Project. This agrees to the Let's Encrypt subscriber terms. Before submitting, point the domain and optional API subdomain DNS records to this VPS and allow inbound port 80 and 443. Certbot is installed by the panel installer; existing installations can run `sudo apt-get install certbot` and reinstall the updated root helper.

Provisioning serves HTTP challenge files under `/var/www/certbot` and a maintenance page while HTTPS is pending. A successful Certbot request activates the site's HTTPS listener and its configured HTTP redirect. New certificates are named `vps-panel-<runtime-key>-<domain-hash>` in `/etc/letsencrypt/live/`. The helper can also keep an existing `vps-panel-<runtime-key>` certificate that covers the domain. Retry issuance after correcting DNS. See `/var/log/letsencrypt/letsencrypt.log` for Certbot diagnostics.

A systemd timer `vps-panel-certbot-renew.timer` checks renewal twice daily. The deploy hook validates and reloads Nginx. ACME registration uses no email; monitor renewal and expiry independently. Existing valid certificates are retained while setup is retried. This flow handles project DNS names; the panel IP certificate setup remains in the installer.

## Older Ubuntu Certbot packages

APT may only provide Certbot 2.9. Selecting IP certificates now installs `certbot>=5.4` in `/opt/vps-panel-certbot` using `python3-venv`. No global pip installation is used. The renewal service and project helper use that absolute executable path. Upgrade it periodically with `/opt/vps-panel-certbot/bin/python -m pip install --upgrade 'certbot>=5.4'`.

Website HTTPS is enabled by default and independent of plain FTP. Certificate failures leave provisioning succeeded with `Provisioned; HTTPS pending`; FTP remains usable and the credentials page allows a retry. Per-user FTP settings do not require TLS for login or transfers.

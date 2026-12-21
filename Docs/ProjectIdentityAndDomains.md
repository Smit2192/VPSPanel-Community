# Project identity and domains

Open **Projects → project → Settings** as an administrator. The display name and project key can change independently. Key changes require confirmation and wait for provisioning jobs to finish. The key appears in the dashboard and new workflow downloads. The panel keeps a separate host key for the application directory, user accounts, systemd units, and Docker resources. Existing GitHub workflows and deployment credentials continue to use those resources. A key change and its audit entry are saved in a single database operation.

## Upgrade an existing VPS

Publish and upload the complete Linux release, then run its bundled `sudo bash install-panel.sh`. The installer applies SQL Server migrations from the staged release using the configured panel database account. It copies the release and starts the panel after migrations succeed. The identity and domain migrations initialize the host key from the existing key and create missing domain mappings from each project's primary and API domains.

## Reconfigure deployment files

Open the project and select **Reconfigure deployment** to regenerate its workflow, Python worker, and systemd units from the saved project settings. The helper replaces files whose contents or permissions differ and reports what it updated. It validates changed unit files and reloads the systemd definitions. If an update fails, the helper restores the previous files.

The workflow uses the component's published output folder to stage files. The worker checks the files it receives against the saved runtime configuration, so a change to the published output folder can update only the workflow. A project with a saved React or Static component will continue to require `index.html` after reconfiguration.

On the **CI/CD workflow** page, download the YAML and commit it under `.github/workflows/` in the configured repository. The VPS keeps a generated copy under `/usr/local/lib/vps-panel/workflows/<project-id>.yml`.

## Diagnose a failed deployment

Check the deployment worker's journal using the project's host key. If the worker reports a component service that failed to start, check that service's journal as well.

```sh
sudo journalctl -u 'vps-panel-deploy@<host-key>.service' -n 100 --no-pager
sudo journalctl -u 'vps-panel-<host-key>-1.service' -n 100 --no-pager
```

If an older worker only shows the systemd exit status, upload the updated `scripts/vps-panel-helper` and `scripts/install-vps-panel-helper.sh` to the same directory on the VPS. Run `sudo bash install-vps-panel-helper.sh` there and select **Reconfigure deployment** for the project. To retry an upload that is still staged on the VPS, run `sudo systemctl start 'vps-panel-deploy@<host-key>.service'`, then check its journal for the error.

### Deploy a Next.js application

Select **Next.js** when creating a project. Set **Source folder** to the folder containing the app's `package.json` and `package-lock.json`, and set **Local service port** to an available port. The app's npm `build` script should produce the standard Next.js build. [Next.js deployment documentation](https://nextjs.org/docs/app/getting-started/deploying#nodejs-server)

GitHub Actions builds a Node.js 22 container image and uploads it as an artifact for one-click deployment or over FTPS with the downloadable workflow. The VPS runs `next start` inside the container and Nginx proxies the configured route. A component deployed below `/` needs a matching `basePath` in its Next.js configuration.

Add runtime environment variables in the panel. If your app needs values during `next build`, supply them to the image build in your GitHub workflow. The default generated build uses repository configuration and excludes local `.env` files. [Next.js environment variable documentation](https://nextjs.org/docs/app/guides/self-hosting#environment-variables)

Download and commit the generated workflow for the Next.js project. For apps that use a static export, select **React** and deploy `out`. [Next.js static export documentation](https://nextjs.org/docs/app/guides/static-exports)

## Manage project certificates

Open **Administration → SSL Manager** to search for project domains, review certificate status and expiry, issue or renew certificates, and edit HTTPS settings. Certificates for monitored external sites are administered on their hosting servers. The installer sets the panel's own HTTPS certificate.

## Add and verify domains

1. Point the hostname's public A and AAAA records at the VPS. Publish an AAAA record when the VPS serves that address.
2. Open **Project settings → Domains** and add the hostname. Keep the old domain listed if you want both names to serve the site during a cutover.
3. Enable SSL to request a Let's Encrypt certificate. The helper verifies the HTTP challenge from public DNS addresses on port 80. While SSL is pending, port 80 serves the ACME challenge and a maintenance page. Correct the reported issue and use **Issue or renew SSL** to retry.
4. Use **Check DNS and web** to verify HTTP and HTTPS. For a wildcard, enter a concrete hostname covered by the wildcard.
5. To redirect www to the bare domain or vice versa, make the destination primary and enable **Redirect to primary** on the source. Nginx forwards the path and query string. Set another primary before removing the current one.

The helper updates the project's Nginx site without rebuilding the application. It backs up the previous configuration in `/etc/nginx/vps-panel-backups/<project-id>/`, atomically replaces the file, and runs `nginx -t` before reloading. For a failed validation or reload, it restores the previous file. Existing shared certificates can continue serving their covered names. New certificates use a dedicated Certbot lineage per domain. A systemd timer checks for renewal twice daily, and successful renewals run the Nginx validation and reload hook.

## Configure wildcard SSL

An administrator with shell access must configure automated DNS-01 validation. In `/etc/vps-panel/acme-dns/`, place the following files under root ownership with group and other write access disabled.

- `zones` lists the exact base names authorized for wildcard issuance, one per line. For `*.staging.example.com`, list `staging.example.com`.
- `authenticate` is an executable hook that creates the `_acme-challenge` TXT record with the provider API and waits for authoritative DNS propagation. It reads `CERTBOT_IDENTIFIER` or `CERTBOT_DOMAIN` and `CERTBOT_VALIDATION` from Certbot.
- `cleanup` is an executable hook that removes the TXT record created for that challenge. Restrict the provider credentials to the authorized zones.

Add the wildcard as a secondary domain with SSL enabled. A wildcard serves one label beneath its base name. Add the base name as a separate domain if the application should also serve it. DNS hooks are used during scheduled renewal as well. [Certbot DNS and hook documentation](https://eff-certbot.readthedocs.io/en/stable/using.html#pre-and-post-validation-hooks)

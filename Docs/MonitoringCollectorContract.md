# Restricted Ubuntu project journal collector

The bundled root-owned `vps-panel-monitoring-helper` accepts only project ID and key through stdin. It verifies the root-owned Nginx site marker and derives fixed service units for that project. It exposes no shell, path, or arbitrary service arguments. Reads are bounded to 200 records from the previous hour and 512 KB per poll. Common named secrets are redacted, but application logs must never contain credentials.

The installer publishes the helper to `/usr/local/sbin` and grants `vpspanel` sudo access to that exact executable with no arguments. The web client times out and kills stalled helpers. The administrator-only SSE endpoint audits stream openings, polls every five seconds, and emits ready/log events. The browser keeps at most 1000 lines. Existing sites registered for HTTPS monitoring have no trusted local service mapping, so their journal remains unavailable.

After upgrading, publish the app, upload its bundled helper, and run the installer. No systemd-journal group membership or general sudo is required. Nginx access/error logs, arbitrary file tails, and process metrics are not implemented by this journal reader.

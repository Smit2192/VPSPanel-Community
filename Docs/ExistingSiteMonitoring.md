# Existing site monitoring

Open Existing sites in the monitoring menu and choose Add existing site. Enter a unique name and the final public HTTPS health URL. Configure edits the endpoint later. Registration creates no FTP credentials or provisioning jobs and does not modify server files.

Checks use the existing collection interval, failure threshold, alerts, and email settings. Redirects and private destinations are blocked. Certificate validation remains enabled. Service resources, logs, and certificate expiry inventory are not discovered automatically.

Monitoring-only projects persist an empty repository URL; MonitoringOnly is a computed property, so no schema migration is required. Deployment actions redirect these records to monitoring. Deployment configuration export/import is for managed projects.

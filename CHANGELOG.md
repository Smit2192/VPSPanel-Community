# Preview notes

## Unreleased

- Add a documentation hub, clear community branding, contributor conduct and responsible vulnerability reporting guidance.
- Check community documentation and common private-file naming patterns alongside the existing build checks.

- Configure Linux projects, generate GitHub Actions workflows and inspect deployment history.
- Review host metrics, project probes and alerts. Project logs require a separate collector.
- Build from source with the staged installer and confirm before host changes.

### Evaluation limits

Use a disposable Debian or Ubuntu x64 VM with .NET 10 SDK and a separate SQL Server test database. Live monitoring and recovery still need verification. Keep the panel private and avoid plain FTP over public networks.

See [setup](README.md#install-from-source) and [verification status](README.md#verification-status).

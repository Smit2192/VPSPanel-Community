# Security policy

VPSPanel Community is a preview of self-hosted deployment and monitoring software. It may configure host services, so evaluate it on a disposable test system before using a production VPS.

## Report a suspected vulnerability

Do **not** publish exploit steps, access credentials, private connection strings, raw logs, or affected server addresses in an issue, pull request or discussion.

1. Open the repository's [Security tab](https://github.com/Smit2192/VPSPanel-Community/security).
2. If private vulnerability reporting is available, use **Report a vulnerability**.
3. If the private reporting option is not available, ask a maintainer for a private reporting channel without including vulnerability details. Use the repository owner's [public profile](https://github.com/Smit2192) to find a contact route.

For a private report, include the affected commit or version, a minimal sanitized reproduction, expected behavior, possible impact, and suggested mitigation if known. Do not include real passwords, API keys, or unrelated personal data.

No response-time or supported-version guarantee is currently established. See [the preview notes](CHANGELOG.md) for scope and verification limits.

## Safe evaluation

- Keep the panel's web process unprivileged; preserve the fixed-operation helper boundary.
- Restrict panel access and use HTTPS. Keep administrative access and deployment credentials least-privileged.
- Store credentials in protected runtime configuration rather than source control.
- Avoid sending real credentials over unencrypted public FTP.
- Use fictional values and sanitized logs in public documentation, examples and screenshots.
- Review [production operations](Docs/ProductionOperations.md), [backup and notifications](Docs/BackupAndNotifications.md), and [the verification status](README.md#verification-status) before a deployment.

## Repository protections

Community checks build and test the application and validate scripts. The repository also checks documentation links and common accidentally tracked private configuration/key filenames. These checks are limited safeguards; they are not a comprehensive vulnerability or secrets scanner.

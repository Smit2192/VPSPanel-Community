# VPSPanel Community documentation

A navigation hub for evaluating the community preview, contributing, and understanding observed behavior. Use a disposable Debian or Ubuntu x64 VM with a separate SQL Server test database; review installer changes before proceeding. The project is a preview, not a production-readiness guarantee.

## Start here

| Goal | Guide |
| :--- | :--- |
| Understand the project | [Project overview](../README.md#project-overview) and [one-minute walkthrough](../README.md#one-minute-tour) |
| Install from source | [Source installation](../README.md#install-from-source) and [local setup](../README.md#local-setup) |
| Review known limitations | [Verification status](../README.md#verification-status), [preview notes](../CHANGELOG.md), [roadmap](../ROADMAP.md) |
| Develop on Windows/WSL | [WSL local development](WslLocalDevelopment.md) |

## Configure and deploy

| Goal | Guide |
| :--- | :--- |
| Create a deployment project | [Project wizard](ProjectWizard.md), [project review](ProjectReview.md) |
| Connect GitHub | [GitHub integration](GitHubIntegration.md), [self-hosted runner](SelfHostedRunner.md) |
| Follow an application deployment | [One-click deployment](OneClickDeployment.md), [server build deployment](ServerBuildDeployment.md) |
| Compose-based projects | [Compose deployment](ComposeDeployment.md) |
| Configure networking | [Project identity and domains](ProjectIdentityAndDomains.md), [SSL settings](ProjectSsl.md) |
| Import configuration | [Configuration import](ProjectConfigurationImport.md) |

## Monitor and operate

| Goal | Guide |
| :--- | :--- |
| Understand metrics and project alerts | [Monitoring](Monitoring.md), [collector contract](MonitoringCollectorContract.md) |
| Integrate the monitoring API | [OpenAPI definition](MonitoringApi.openapi.yaml) |
| Monitor an existing site | [Existing site monitoring](ExistingSiteMonitoring.md) |
| Manage accounts | [User access](UserAccess.md) |
| Review production precautions | [Operations](ProductionOperations.md), [backup and notifications](BackupAndNotifications.md), [existing FTP recovery](ExistingFtpRecovery.md) |

## Architecture at a glance

```mermaid
flowchart LR
  B[Browser] -->|HTTPS and authorization| P[Unprivileged MVC panel]
  P <-->|EF Core| D[(SQL Server)]
  P -->|Validated fixed-operation request| H[Restricted Linux helper]
  H --> S[Project services]
```

The web process must not run as root. For precise trust boundaries and supported behavior, read the [architecture overview](../README.md#architecture-and-trust-boundary). The diagram describes the intended provisioning relationship; it does not imply that every deployment or monitoring component has been independently verified.

## Community

- [Contribution guide](../CONTRIBUTING.md)
- [Code of conduct](../CODE_OF_CONDUCT.md)
- [Security policy and safe vulnerability reporting](../SECURITY.md)
- [Open issues](https://github.com/Smit2192/VPSPanel-Community/issues)
- [Report a problem or request a feature](https://github.com/Smit2192/VPSPanel-Community/issues/new/choose)

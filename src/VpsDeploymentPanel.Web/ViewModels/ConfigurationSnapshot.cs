namespace VpsDeploymentPanel.Web.ViewModels;

public sealed record ConfigurationSnapshot(
    int SchemaVersion,
    DateTimeOffset ExportedAtUtc,
    string ExportType,
    IReadOnlyList<ProjectConfigurationSnapshot> Projects);

public sealed record ProjectConfigurationSnapshot(
    Guid Id,
    string Name,
    string Key,
    string? Description,
    string Domain,
    string? ApiSubdomain,
    string RepositoryUrl,
    string Branch,
    string Environment,
    bool SslEnabled,
    string Strategy,
    int RollbackRetention,
    IReadOnlyList<ComponentConfigurationSnapshot> Components,
    DeploymentSettingsSnapshot? Deployment,
    IReadOnlyList<ProjectDomainSnapshot> Domains);

public sealed record ComponentConfigurationSnapshot(
    string Name,
    string Technology,
    string SourceDirectory,
    string? ProjectFile,
    string? PackageManager,
    string? PackageManagerVersion,
    string? BuildCommand,
    string? TestCommand,
    string OutputDirectory,
    string DeploymentDestination,
    string? Route,
    string? HealthCheckUrl,
    string? ServiceName,
    int? Port,
    bool SpaFallback,
    string? RepositoryUrl = null,
    string? Branch = null);

public sealed record DeploymentSettingsSnapshot(
    string FtpsHost,
    int FtpsPort,
    string RemoteDirectory,
    int HealthCheckTimeoutSeconds,
    int HealthCheckRetries,
    string MigrationStrategy);

public sealed record ProjectDomainSnapshot(string HostName, bool IsPrimary, bool? SslEnabled = null, bool RedirectToPrimary = false, bool RedirectHttpToHttps = true);

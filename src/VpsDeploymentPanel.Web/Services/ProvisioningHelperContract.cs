using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.Services;

// The web process sends only structured requests to a separately installed root-owned helper.
public enum ProvisioningOperation { ReconcileProject, ValidateNginx, ReloadProjectServices, IssueCertificate }

public sealed record ProvisioningRequest(
    [property: Required] Guid RequestId,
    [property: Required] Guid ProjectId,
    [property: Required, StringLength(50, MinimumLength = 1)] string ProjectKey,
    [property: Required] ProvisioningOperation Operation,
    [property: Required] string Domain,
    string? ApiSubdomain,
    bool SslEnabled,
    int RollbackRetention,
    [property: Required] string FtpUsername,
    [property: Required] string FtpPassword,
    [property: Required] IReadOnlyList<ProvisioningComponentRequest> Components,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
    IReadOnlyList<ProjectDomainRequest>? Domains = null,
    bool LocalOnly = false);

public sealed record ProjectReconfigurationRequest(Guid ProjectId, string ProjectKey, string Domain,
    string FtpUsername, int RollbackRetention, IReadOnlyList<ProvisioningComponentRequest> Components,
    string Workflow, string Operation = "reconfigureProject");

public sealed record ProjectDomainRequest(string HostName, bool IsPrimary, bool SslEnabled, bool RedirectToPrimary, bool RedirectHttpToHttps);
public sealed record ProjectDomainsRequest(Guid ProjectId, string ProjectKey, IReadOnlyList<ProjectDomainRequest> Domains, IReadOnlyList<ProvisioningComponentRequest> Components, string? RenewHost = null, bool ReconcileOnly = false, string? IssueHost = null, bool LocalOnly = false, string Operation = "configureDomains");
public sealed record ProjectCertificateStatusRequest(Guid ProjectId, string ProjectKey, IReadOnlyList<ProjectDomainRequest> Domains, string Operation = "readDomainCertificates");
public sealed record DomainCertificateStatus(string HostName, string Status, DateTimeOffset? ExpiresAt, string? SafeError = null);

public sealed record ProvisioningComponentRequest(
    [property: Required, StringLength(80, MinimumLength = 1)] string Name,
    [property: Required] string Technology,
    [property: Required] string SourceDirectory,
    [property: Required] string OutputDirectory,
    [property: Required] string DeploymentDestination,
    string? EntryPoint,
    string? ServiceName,
    string? Route,
    int? Port,
    bool SpaFallback,
    bool HostsReact = false,
    Guid? ComponentId = null)
{
    public static ProvisioningComponentRequest[] ForProject(Models.DeploymentProject project) => project.ComponentsForDeployment()
        .Select(component => FromComponent(component) with
        {
            HostsReact = project.Strategy == Models.DeploymentStrategy.AspNetCoreHostedReact &&
                component.Technology == Models.ComponentTechnology.AspNetCore,
            ComponentId = project.UsesComponentRepositories ? component.Id : null
        }).ToArray();

    public static ProvisioningComponentRequest FromComponent(Models.DeploymentComponent component) => new(
        component.Name, component.Technology.ToString(), component.SourceDirectory, component.OutputDirectory,
        component.DeploymentDestination,
        component.Technology switch
        {
            Models.ComponentTechnology.AspNetCore when component.ProjectFile is not null => Path.GetFileNameWithoutExtension(component.ProjectFile) + ".dll",
            Models.ComponentTechnology.Node or Models.ComponentTechnology.Docker => component.ProjectFile,
            _ => null
        },
        component.ServiceName, component.Route, component.Port, component.SpaFallback);
}

public sealed record ProvisioningResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage, IReadOnlyList<DomainCertificateStatus>? Certificates = null);

public sealed record ProjectDeletionRequest(
    Guid RequestId,
    Guid ProjectId,
    string ProjectKey,
    string Domain,
    string FtpUsername,
    string Operation = "deleteProject");

public sealed record ProjectDeletionResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage, string? ArchiveFileName);
public sealed record ProjectArtifactRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain,
    string FtpUsername, Guid DeploymentId, string CommitSha, int MaxArtifactMiB = Models.ArtifactSizeLimits.DefaultMiB,
    string Operation = "deployArtifact", Guid? ComponentId = null);
public sealed record ServerBuildComponent(string Technology, string SourceDirectory, string OutputDirectory,
    string DeploymentDestination, string? ProjectFile, string? PackageManager, string? PackageManagerVersion,
    IReadOnlyDictionary<string, string>? DockerBuildArguments, IReadOnlyList<string>? NodePackages);
public sealed record ServerBuildRequest(Guid RequestId, Guid ProjectId, string ProjectKey, Guid DeploymentId,
    string CommitSha, IReadOnlyList<ServerBuildComponent> Components, int MaxArtifactMiB,
    string Strategy, IReadOnlyDictionary<string, string>? BuildEnvironment = null, string Operation = "buildServerArtifact");
public sealed record ProjectRollbackRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain,
    string FtpUsername, string CommitSha, string Operation = "rollbackProject", Guid? ComponentId = null);
public sealed record ProjectDiskUsageRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain,
    string Operation = "projectDiskUsage");
public sealed record ProjectDiskUsageResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage, long? DiskBytes);

public sealed record ProjectServiceControlRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain, string Action, string Operation = "controlProject");
public sealed record ProjectServiceControlResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage);
public sealed record ProjectPackageInfo(string Name, string Version, bool IsDevDependency, string SourcePath);
public sealed record ProjectPackagesRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain, string Operation = "readPackages");
public sealed record ProjectPackagesResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage, IReadOnlyList<ProjectPackageInfo>? Packages);
public sealed record ProjectFilesRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain, string Path,
    string Operation = "readProjectFiles", Guid? ComponentId = null);
public sealed record ProjectFileEntry(string Name, bool IsDirectory, long Size);
public sealed record ProjectFilesResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage,
    IReadOnlyList<ProjectFileEntry>? Entries, string? Content, bool Truncated);
public sealed record ProjectFileSaveRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Domain, string Path,
    string Content, string ExpectedHash, string Operation = "saveProjectFile", Guid? ComponentId = null);
public sealed record ProjectFileSaveResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage, string? BackupId);
public sealed record DatabaseInventoryRequest(Guid RequestId, string? MssqlAdminPassword = null, string Operation = "databaseInventory");
public sealed record DatabaseEngineInventory(string Engine, bool Installed, bool Running, IReadOnlyList<string> Databases, string? SafeMessage, string? SetupState);
public sealed record DatabaseInventoryResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage,
    IReadOnlyList<DatabaseEngineInventory>? Engines);
public sealed record DatabaseSetupRequest(Guid RequestId, string Engine, bool AcceptEula, string Operation = "databaseSetup");
public sealed record ProjectDatabaseCreateRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Engine,
    string DatabasePassword, string DatabaseName, string? MssqlAdminPassword = null, string Operation = "createProjectDatabase");
public sealed record ProjectDatabaseCreateResult(bool Succeeded, string Stage, string? ErrorCode, string? SafeMessage,
    string? DatabaseName, string? Username, string? Password);
public sealed record ProjectDatabaseAccessRequest(Guid RequestId, Guid ProjectId, string ProjectKey, string Engine,
    string DatabaseName, string Username, string DatabasePassword, string AccessMode, string? AllowedIp,
    string Operation = "configureDatabaseAccess");

public sealed record ComposeProfilesRequest(string Operation = "listComposeProfiles");
public sealed record ComposeDeployRequest(string Key, string Operation = "startComposeDeployment");
public sealed record ComposeDeploymentStatus(string State, string Stage, string? Message, string Unit, DateTimeOffset StartedAt, string? RunId = null)
{
    public bool IsPending => State is "Queued" or "Running";
}
public sealed record ComposeDeploymentProfile(string Key, string Name, IReadOnlyList<string> Services,
    ComposeDeploymentStatus? Status, string? Error);
public sealed record ComposeProfilesResult(bool Succeeded, string? SafeMessage, IReadOnlyList<ComposeDeploymentProfile>? Profiles);
public sealed record ComposeBuildArtifact(Guid ArtifactId, string CommitSha);
public sealed record ManagedComposeActivation(Guid RunId, ManagedComposeProfile Profile, ComposeBuildArtifact Api,
    ComposeBuildArtifact Web, string? BootstrapSql, int MaxArtifactMiB, bool LocalOnly,
    string Operation = "activateManagedCompose");
public sealed record ManagedComposeStatusRequest(Guid ProfileId, string Operation = "managedComposeStatus");
public sealed record ManagedComposeStatusResult(bool Succeeded, string? SafeMessage, ComposeDeploymentStatus? Status);
public sealed record ManagedComposeDeleteRequest(Guid ProfileId, string Operation = "deleteManagedCompose");

public interface IProvisioningHelperClient
{
    Task<ProvisioningResult> SubmitAsync(ProvisioningRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> ReconfigureProjectAsync(ProjectReconfigurationRequest request, CancellationToken cancellationToken);
    Task<ProjectDeletionResult> DeleteProjectAsync(ProjectDeletionRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> DeployArtifactAsync(ProjectArtifactRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> BuildServerArtifactAsync(ServerBuildRequest request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Server build is not supported by this helper client.");
    Task<ProvisioningResult> RollbackProjectAsync(ProjectRollbackRequest request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Rollback is not supported by this helper client.");
    Task<ProjectDiskUsageResult> ProjectDiskUsageAsync(ProjectDiskUsageRequest request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Project disk usage is not supported by this helper client.");
    Task<ProjectServiceControlResult> ControlProjectAsync(ProjectServiceControlRequest request, CancellationToken cancellationToken);
    Task<ProjectPackagesResult> ReadProjectPackagesAsync(ProjectPackagesRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> ConfigureDomainsAsync(ProjectDomainsRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> ReadDomainCertificatesAsync(ProjectCertificateStatusRequest request, CancellationToken cancellationToken);
    Task<ProjectFilesResult> ReadProjectFilesAsync(ProjectFilesRequest request, CancellationToken cancellationToken);
    Task<ProjectFileSaveResult> SaveProjectFileAsync(ProjectFileSaveRequest request, CancellationToken cancellationToken);
    Task<DatabaseInventoryResult> DatabaseInventoryAsync(DatabaseInventoryRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> SetupDatabaseAsync(DatabaseSetupRequest request, CancellationToken cancellationToken);
    Task<ProjectDatabaseCreateResult> CreateProjectDatabaseAsync(ProjectDatabaseCreateRequest request, CancellationToken cancellationToken);
    Task<ProvisioningResult> ConfigureDatabaseAccessAsync(ProjectDatabaseAccessRequest request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Database access is not supported by this helper client.");
    Task<ComposeProfilesResult> ReadComposeProfilesAsync(CancellationToken cancellationToken)
        => throw new NotSupportedException("Compose deployment is not supported by this helper client.");
    Task<ProvisioningResult> StartComposeDeploymentAsync(ComposeDeployRequest request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Compose deployment is not supported by this helper client.");
    Task<ProvisioningResult> ActivateManagedComposeAsync(ManagedComposeActivation request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Managed Compose activation is unavailable.");
    Task<ManagedComposeStatusResult> ReadManagedComposeStatusAsync(Guid profileId, CancellationToken cancellationToken)
        => throw new NotSupportedException("Managed Compose status is unavailable.");
    Task<ProvisioningResult> DeleteManagedComposeAsync(Guid profileId, CancellationToken cancellationToken)
        => throw new NotSupportedException("Managed Compose deletion is unavailable.");
}

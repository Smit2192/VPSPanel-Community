using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.ViewModels;

public sealed class ManagedComposeInput
{
    [Required, StringLength(70)] public string Name { get; set; } = "";
    public bool Https { get; set; } = true;
    public ComposeImageInput Api { get; set; } = new() { HostPort = 5481, ContainerPort = 5481, ReadinessPath = "/health/ready", ReadinessStatus = "healthy" };
    public ComposeImageInput Web { get; set; } = new() { HostPort = 3481, ContainerPort = 3481, ReadinessPath = "/login" };
    [StringLength(30)] public string? DatabaseName { get; set; }
    [StringLength(512)] public string? BootstrapSqlPath { get; set; }
    [StringLength(512)] public string? UploadsPath { get; set; }
    [StringLength(512)] public string? LogsPath { get; set; }
    [Range(1, 60000)] public int? VolumeOwner { get; set; }
    [StringLength(4096)] public string? MigrationCommand { get; set; }
    [StringLength(4096)] public string? MigrationEntrypoint { get; set; }
    [StringLength(15000)] public string? MigrationEnvironment { get; set; }
    [StringLength(4096)] public string? SetupCommand { get; set; }
    [StringLength(4096)] public string? SetupEntrypoint { get; set; }
    [StringLength(10000)] public string? SetupEnvironment { get; set; }
}

public sealed class ComposeImageInput
{
    [Required, StringLength(2048)] public string RepositoryUrl { get; set; } = "";
    [Required, StringLength(100)] public string Branch { get; set; } = "master";
    [Required, StringLength(512)] public string SourceDirectory { get; set; } = ".";
    [Required, StringLength(512)] public string Dockerfile { get; set; } = "Dockerfile";
    [Required, StringLength(253)] public string Domain { get; set; } = "";
    [Range(1024, 65535)] public int HostPort { get; set; }
    [Range(1, 65535)] public int ContainerPort { get; set; }
    [Required, StringLength(200)] public string ReadinessPath { get; set; } = "/";
    [StringLength(80)] public string? ReadinessStatus { get; set; }
    [StringLength(15000)] public string? Environment { get; set; }
    [StringLength(8000)] public string? BuildArguments { get; set; }
    [StringLength(80)] public string? BuildTarget { get; set; }
    [StringLength(4096)] public string? Command { get; set; }
    [StringLength(4096)] public string? Entrypoint { get; set; }
}

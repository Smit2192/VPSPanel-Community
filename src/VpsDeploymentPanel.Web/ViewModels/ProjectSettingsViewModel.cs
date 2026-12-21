using System.ComponentModel.DataAnnotations;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.ViewModels;

public sealed class ComponentRepositoryInput
{
    public Guid Id { get; set; }
    [Required, StringLength(2048)] public string RepositoryUrl { get; set; } = "";
    [Required, StringLength(100)] public string Branch { get; set; } = "";
    [Required, StringLength(512)] public string SourceDirectory { get; set; } = ".";
    [StringLength(512)] public string? ProjectFile { get; set; }
}

public sealed class ProjectSettingsViewModel
{
    public required DeploymentProject Project { get; init; }
    public IReadOnlyList<ProjectDomain> Domains { get; init; } = [];
    public IReadOnlyDictionary<Guid, SslCertificateRecord> Certificates { get; init; } = new Dictionary<Guid, SslCertificateRecord>();
    public string? FtpUsername { get; init; }
    public DeploymentConfiguration? Deployment { get; init; }
    public IReadOnlyDictionary<Guid, Dictionary<string, string>> DockerBuildArguments { get; init; } = new Dictionary<Guid, Dictionary<string, string>>();
    public IReadOnlyDictionary<string, string> PublicBuildVariables { get; init; } = new Dictionary<string, string>();
    public string? LinuxUser => Project.MonitoringOnly ? null : $"vps_{(Project.RuntimeKey ?? Project.Key)[..Math.Min((Project.RuntimeKey ?? Project.Key).Length, 15)]}_{Project.Id.ToString("N")[..8]}";
}

public sealed class ProjectRenameInput
{
    [Required, StringLength(80)] public string Name { get; set; } = "";
    [Required, StringLength(50)] public string Key { get; set; } = "";
    public bool ConfirmKeyChange { get; set; }
}

public sealed class ProjectDomainInput
{
    public Guid? DomainId { get; set; }
    [Required, StringLength(253)] public string HostName { get; set; } = "";
    public bool IsPrimary { get; set; }
    public bool SslEnabled { get; set; }
    public bool RedirectToPrimary { get; set; }
    public bool RedirectHttpToHttps { get; set; }
    public bool ConfirmRoutingChange { get; set; }
}

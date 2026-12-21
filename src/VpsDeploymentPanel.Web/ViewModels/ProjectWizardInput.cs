using System.ComponentModel.DataAnnotations;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.ViewModels;

public sealed class ProjectWizardInput
{
    [RegularExpression("^(dotnet|dotnet-react|react|static|fullstack|node|nextjs|docker|php|custom)$")]
    public string SetupTemplate { get; set; } = "dotnet";
    public List<string> AssignedUserIds { get; set; } = [];
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
    public List<ProjectUserOption> AvailableUsers { get; set; } = [];
    [Required, StringLength(80)] public string Name { get; set; } = "";
    [Required, StringLength(50)] public string Key { get; set; } = "";
    [StringLength(500)] public string? Description { get; set; }
    [Required, StringLength(253)] public string Domain { get; set; } = "";
    [StringLength(253)] public string? ApiSubdomain { get; set; }
    [Required, Url, StringLength(2048)] public string RepositoryUrl { get; set; } = "";
    [Required, StringLength(100)] public string Branch { get; set; } = "main";
    [Required, StringLength(30)] public string Environment { get; set; } = "Production";
    public bool SslEnabled { get; set; } = true;
    public bool SeparateRepositories { get; set; }
    public DeploymentStrategy Strategy { get; set; }
    [Range(1, 100)] public int RollbackRetention { get; set; } = 5;
    [Range(1, 2)] public int ComponentCount { get; set; } = 1;
    public List<ComponentWizardInput> Components { get; set; } = [new()];
    public string? EnvironmentVariables { get; set; } = "";
    [RegularExpression("^(None|Existing|New)$")]
    public string DatabaseChoice { get; set; } = "None";
    public string? DatabaseEngine { get; set; }
    public string? DatabaseName { get; set; }
    public string? DatabaseAdminPassword { get; set; }
}

public sealed record ProjectUserOption(string Id, string Email);

public sealed class ProjectSharingInput
{
    public Guid ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    public List<string> AssignedUserIds { get; set; } = [];
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
    public List<ProjectUserOption> AvailableUsers { get; set; } = [];
}

public sealed class ComponentWizardInput
{
    [Required, StringLength(80)] public string Name { get; set; } = "";
    public ComponentTechnology Technology { get; set; }
    [StringLength(2048)] public string? RepositoryUrl { get; set; }
    [StringLength(100)] public string? Branch { get; set; }
    [Required, StringLength(512)] public string SourceDirectory { get; set; } = ".";
    [StringLength(512)] public string? ProjectFile { get; set; }
    [StringLength(30)] public string? PackageManager { get; set; }
    [StringLength(30)] public string? PackageManagerVersion { get; set; }
    [Required, StringLength(512)] public string OutputDirectory { get; set; } = "dist";
    [Required, StringLength(512)] public string DeploymentDestination { get; set; } = "web";
    [StringLength(512)] public string? Route { get; set; }
    [StringLength(1000), Url] public string? HealthCheckUrl { get; set; }
    [StringLength(100)] public string? ServiceName { get; set; }
    [Range(1, 65535)] public int? Port { get; set; }
    public bool SpaFallback { get; set; }
}

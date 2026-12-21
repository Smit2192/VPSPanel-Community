using System.ComponentModel.DataAnnotations;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.ViewModels;

public sealed class NodePackagesViewModel
{
    public Guid ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    public IReadOnlyList<DeploymentComponent> Components { get; set; } = [];
    public IReadOnlyList<NodePackageDisplay> RepositoryPackages { get; set; } = [];
    public string? RepositoryMessage { get; set; }
    public Guid ComponentId { get; set; }
    [Required, StringLength(214)] public string Name { get; set; } = "";
    [Required, StringLength(100)] public string Version { get; set; } = "latest";
    public bool IsDevDependency { get; set; }
}

public sealed record NodePackageDisplay(string Name, string Version, bool IsDevDependency);

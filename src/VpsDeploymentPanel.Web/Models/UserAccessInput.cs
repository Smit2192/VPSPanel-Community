using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.Models;

public sealed class UserAccessInput
{
    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;
    [DataType(DataType.Password), StringLength(128, MinimumLength = 14)]
    public string? Password { get; set; }
    [Display(Name = "Full administrator access")]
    public bool FullAccess { get; set; }
    public bool Enabled { get; set; } = true;
    public List<Guid> ProjectIds { get; set; } = [];
    public List<DeploymentProject> AvailableProjects { get; set; } = [];
}

public sealed record PanelUserRow(string Id, string Email, bool FullAccess, bool Enabled, int ProjectCount);
public sealed record AssignedProjectDetails(DeploymentProject Project, List<ProjectHealthCheck> Health, List<MonitoringAlert> Alerts);

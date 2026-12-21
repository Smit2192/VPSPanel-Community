namespace VpsDeploymentPanel.Web.ViewModels;

public sealed class EnvironmentVariablesViewModel
{
    public Guid ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    [System.ComponentModel.DataAnnotations.StringLength(1700000)] public string? Changes { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(26000)] public string? RemoveKeys { get; set; }
    [System.ComponentModel.DataAnnotations.StringLength(26000)] public string? RequiredKeys { get; set; }
    public bool ApplyNow { get; set; }
    public string[] ExistingKeys { get; set; } = [];
    public EnvironmentVariablesViewModel() { }
    public EnvironmentVariablesViewModel(Guid projectId, string projectName, string[] existingKeys) => (ProjectId, ProjectName, ExistingKeys) = (projectId, projectName, existingKeys);
}

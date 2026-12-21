namespace VpsDeploymentPanel.Web.ViewModels;

public sealed record WorkflowPreview(string FileName, string Yaml, string[] RequiredVariables, string[] RequiredSecrets);

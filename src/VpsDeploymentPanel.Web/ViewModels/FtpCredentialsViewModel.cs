namespace VpsDeploymentPanel.Web.ViewModels;

public sealed record FtpCredentialsViewModel(Guid ProjectId, string ProjectName, string Environment, string? Username, string? Password, bool IsProvisioned, bool CanRetry, string ProvisioningStatus);

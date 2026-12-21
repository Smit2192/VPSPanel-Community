using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.ViewModels;

public sealed record SslManagerViewModel(string Search, IReadOnlyList<SslManagerRow> Domains);

public sealed record SslManagerRow(ProjectDomain Domain, string ProjectName, bool MonitoringOnly, SslCertificateRecord? Certificate)
{
    public string Status
    {
        get
        {
            if (!Domain.SslEnabled) return "Disabled";
            if (MonitoringOnly) return "External";
            if (Certificate?.ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow) return "Expired";
            return Certificate?.Status ?? "Pending SSL";
        }
    }
}

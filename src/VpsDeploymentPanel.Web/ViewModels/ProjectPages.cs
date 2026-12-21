using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.ViewModels;

public sealed record ProjectDeploymentsView(DeploymentProject Project, List<DeploymentRelease> Releases,
    List<DeploymentHistory> History, List<ProvisioningJob> Jobs, bool ProvisioningEnabled, bool DeploymentEnabled = false, bool LocalOnly = false);
public sealed record ProjectDomainStatus(string HostName, bool Primary, DateTimeOffset? DnsVerifiedAt, SslCertificateRecord? Certificate,
    ProjectHttpsStatus LiveHttps);
public sealed record ProjectDomainsView(DeploymentProject Project, List<ProjectDomainStatus> Domains);

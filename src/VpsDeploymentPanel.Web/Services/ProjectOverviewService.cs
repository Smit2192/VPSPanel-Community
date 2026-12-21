using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed record ProjectAttention(string Message, string Controller, string Action);
public sealed record ProjectHttpsStatus(string Website, string Ssl, DateTimeOffset? ExpiresAt, string Detail, DateTimeOffset CheckedAt);
public sealed record ProjectOverview(
    DeploymentProject Project,
    ProjectHttpsStatus Https,
    IReadOnlyList<ProjectServiceStatus> Services,
    DeploymentRelease? LatestRelease,
    DeploymentRelease? RollbackCandidate,
    IReadOnlyList<ProjectAttention> Attention,
    IReadOnlyList<DeploymentHistory> Activity,
    IReadOnlyList<ProvisioningJob> Provisioning,
    double? CpuPercent,
    long? MemoryBytes,
    long? ProjectDiskBytes,
    double? ServerDiskPercent,
    int ErrorsLast24Hours);

public sealed class ProjectOverviewService(ApplicationDbContext db, IConfiguration configuration,
    GitHubClient github, GitHubConnectionStore connections, ProjectDeploymentSettings settings,
    ProjectConfigurationValidator validator, IProvisioningHelperClient helper)
{
    public async Task<ProjectOverview> Get(DeploymentProject project, string actorUserId, CancellationToken ct)
    {
        var id = project.Id;
        var httpsTask = CheckLocalHttps(project.Domain, ct, sslEnabled: project.SslEnabled && !configuration.GetValue<bool>("Deployment:LocalOnly"));
        var diskTask = ReadProjectDisk(project, ct);
        var services = await db.ProjectServiceStatuses.AsNoTracking().Where(x => x.ProjectId == id)
            .OrderByDescending(x => x.CheckedAt).Take(80).ToListAsync(ct);
        var latestServices = services.GroupBy(x => x.ServiceName).Select(x => x.First()).ToList();
        var latestRelease = await db.DeploymentReleases.AsNoTracking().Where(x => x.ProjectId == id)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var rollbackCandidate = project.UsesComponentRepositories ? null : await db.DeploymentReleases.AsNoTracking()
            .Where(x => x.ProjectId == id && x.ComponentId == null && x.Status == "Deployed" && !x.IsActive)
            .OrderByDescending(x => x.ActivatedAt).FirstOrDefaultAsync(ct);
        var activity = await db.DeploymentHistory.AsNoTracking().Where(x => x.ProjectId == id && x.Stage != ArtifactDeploymentWorker.ContextStage)
            .OrderByDescending(x => x.OccurredAt).Take(5).ToListAsync(ct);
        var provisioning = await db.ProvisioningJobs.AsNoTracking().Where(x => x.ProjectId == id)
            .OrderByDescending(x => x.CreatedAt).Take(5).ToListAsync(ct);
        var since = DateTimeOffset.UtcNow.AddHours(-24);
        var errors = await db.DeploymentHistory.AsNoTracking().CountAsync(x => x.ProjectId == id && x.OccurredAt >= since && x.Outcome == "Failed", ct)
            + await db.ProjectHealthChecks.AsNoTracking().CountAsync(x => x.ProjectId == id && x.CheckedAt >= since && x.Status == "Unhealthy", ct);
        var metrics = await db.ProjectMetricSnapshots.AsNoTracking().Where(x => x.ProjectId == id)
            .OrderByDescending(x => x.CollectedAt).Take(80).ToListAsync(ct);
        var currentMetrics = metrics.GroupBy(x => x.ComponentId).Select(x => x.First())
            .Where(x => x.CollectedAt >= DateTimeOffset.UtcNow.AddMinutes(-10)).ToList();
        var disk = await db.SystemMetricSnapshots.AsNoTracking().OrderByDescending(x => x.CollectedAt)
            .Select(x => x.DiskUsagePercent).FirstOrDefaultAsync(ct);
        var https = await httpsTask;
        if (https.Ssl == "Error" && provisioning.FirstOrDefault()?.Status is ProvisioningJobStatus.Queued or ProvisioningJobStatus.Running)
            https = https with { Ssl = "Issuing", Website = "Maintenance", Detail = "Project setup is still preparing HTTPS." };
        var attention = new List<ProjectAttention>();
        if (https.Ssl == "Error") attention.Add(new("HTTPS certificate needs attention: " + https.Detail, "Projects", "Domains"));
        else if (https.ExpiresAt <= DateTimeOffset.UtcNow.AddDays(14)) attention.Add(new("HTTPS certificate expires soon. Check automatic renewal.", "Projects", "Domains"));
        if (https.Website is "Maintenance" or "Down") attention.Add(new("Website is " + https.Website.ToLowerInvariant() + ". Review the deployment and service logs.", "Projects", "Deployments"));
        if (latestRelease?.Status == "Failed") attention.Add(new("Latest deployment failed. Open its logs.", "Projects", "Deployments"));
        if (!configuration.GetValue<bool>("Deployment:Enabled") || !Directory.Exists("/var/lib/vps-panel/artifacts"))
            attention.Add(new("One-click deployment is not ready on this server.", "Deployment", "Index"));
        if (!github.Options.Configured) attention.Add(new("GitHub App is not configured.", "GitHub", "Index"));
        else
        {
            try { if (await connections.Read(actorUserId, ct) is null) attention.Add(new("Connect your GitHub account to deploy.", "GitHub", "Index")); }
            catch (GitHubException) { attention.Add(new("Reconnect your GitHub account to deploy.", "GitHub", "Index")); }
        }
        var missing = await settings.MissingVariables(id, ct);
        if (missing.Count > 0) attention.Add(new("Required environment variables are missing: " + string.Join(", ", missing), "Projects", "EnvironmentVariables"));
        if (validator.Validate(project).Count > 0) attention.Add(new("Project configuration needs review before deployment.", "Projects", "Details"));
        return new(project, https, latestServices, latestRelease, rollbackCandidate, attention, activity, provisioning,
            currentMetrics.Any(x => x.CpuUsagePercent.HasValue) ? currentMetrics.Sum(x => x.CpuUsagePercent ?? 0) : null,
            currentMetrics.Any(x => x.MemoryUsedBytes.HasValue) ? currentMetrics.Sum(x => x.MemoryUsedBytes ?? 0) : null,
            await diskTask, disk, errors);
    }

    private async Task<long?> ReadProjectDisk(DeploymentProject project, CancellationToken ct)
    {
        try
        {
            var result = await helper.ProjectDiskUsageAsync(new(Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, project.Domain), ct);
            return result.Succeeded ? result.DiskBytes : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HelperInvocationException or NotSupportedException) { return null; }
    }

    public static async Task<ProjectHttpsStatus> CheckLocalHttps(string domain, CancellationToken ct, bool sslEnabled = true)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        if (!sslEnabled) return new("Unknown", "Disabled", null, "HTTPS is disabled for this domain.", checkedAt);
        if (domain.StartsWith("*.", StringComparison.Ordinal))
            return new("Unknown", "Not checked", null, "Use a concrete hostname for a wildcard TLS check.", checkedAt);
        if (string.IsNullOrWhiteSpace(domain)) return new("Unknown", "Unknown", null, "No domain configured.", checkedAt);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, 443, timeout.Token);
            using var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = domain,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, timeout.Token);
            using var certificate = ssl.RemoteCertificate is null ? null : new System.Security.Cryptography.X509Certificates.X509Certificate2(ssl.RemoteCertificate);
            DateTimeOffset? expiry = certificate is null ? null : new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
            var request = System.Text.Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {domain}\r\nConnection: close\r\n\r\n");
            await ssl.WriteAsync(request, timeout.Token);
            using var reader = new StreamReader(ssl, System.Text.Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            var statusLine = await reader.ReadLineAsync(timeout.Token);
            var parts = statusLine?.Split(' ', 3);
            var status = parts?.Length >= 2 && int.TryParse(parts[1], out var code) ? code : 0;
            var website = status == 503 ? "Maintenance" : status is >= 200 and < 400 ? "Online" : "Down";
            return new(website, "Valid", expiry, $"Local HTTPS returned HTTP {status}.", checkedAt);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is AuthenticationException or IOException or SocketException or OperationCanceledException or InvalidOperationException)
        {
            return new("Down", "Error", null, ex is AuthenticationException ? "Certificate validation failed for this domain." : "Local HTTPS could not be reached.", checkedAt);
        }
    }
}

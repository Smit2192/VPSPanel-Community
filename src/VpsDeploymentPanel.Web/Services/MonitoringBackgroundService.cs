using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class MonitoringBackgroundService(IServiceScopeFactory scopes, ILogger<MonitoringBackgroundService> logger, PanelOperationGate gate, ProjectJournalClient journal, IProvisioningHelperClient helper, IConfiguration settings) : BackgroundService
{
    private readonly HttpClient _healthClient = CreateHealthClient();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(60);
            try
            {
                using var operation = await gate.EnterAsync(stoppingToken);
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var configuration = await db.MonitoringConfigurations.FirstOrDefaultAsync(stoppingToken);
                if (configuration is null)
                {
                    configuration = new MonitoringConfiguration();
                    db.MonitoringConfigurations.Add(configuration);
                    await db.SaveChangesAsync(stoppingToken);
                }
                delay = TimeSpan.FromSeconds(Math.Clamp(configuration.CollectionIntervalSeconds, 15, 3600));
                await CollectSystemMetricsAsync(db, configuration, scope.ServiceProvider.GetRequiredService<ISystemMetricsCollector>(), stoppingToken);
                if (DateTimeOffset.UtcNow - (configuration.LastHealthCheckAt ?? DateTimeOffset.MinValue) >= TimeSpan.FromSeconds(Math.Clamp(configuration.HealthCheckIntervalSeconds, 15, 3600)))
                {
                    await CheckProjectsAsync(db, configuration, stoppingToken);
                    configuration.LastHealthCheckAt = DateTimeOffset.UtcNow;
                }
                if (configuration.LastCleanupAt is null || DateTimeOffset.UtcNow - configuration.LastCleanupAt >= TimeSpan.FromHours(24))
                {
                    await RetainHistoryAsync(db, configuration.HistoryRetentionDays, stoppingToken);
                    configuration.LastCleanupAt = DateTimeOffset.UtcNow;
                }
                await db.SaveChangesAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<EmailAlertDispatcher>().DispatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Monitoring collection cycle failed."); }
            await Task.Delay(delay, stoppingToken);
        }
    }

    private static async Task CollectSystemMetricsAsync(ApplicationDbContext db, MonitoringConfiguration configuration, ISystemMetricsCollector collector, CancellationToken cancellationToken)
    {
        var snapshot = await collector.CollectAsync(cancellationToken);
        db.SystemMetricSnapshots.Add(snapshot);
        configuration.LastSystemCollectionAt = snapshot.CollectedAt;
        configuration.LastCollectorError = snapshot.CollectionError;
        if (snapshot.CollectionError is not null) return;
        var cpuHigh = await IsSustainedAsync(db.SystemMetricSnapshots.OrderByDescending(item => item.CollectedAt).Select(item => item.CpuUsagePercent), snapshot.CpuUsagePercent, configuration.CpuWarningPercent, cancellationToken);
        await UpdateThresholdAlertAsync(db, "system:cpu", null, "Cpu", cpuHigh, $"CPU usage remains above {configuration.CpuWarningPercent}%.", cancellationToken);
        var memoryPercent = snapshot.MemoryTotalBytes is > 0 ? snapshot.MemoryUsedBytes * 100d / snapshot.MemoryTotalBytes : null;
        var memoryHigh = await IsSustainedAsync(db.SystemMetricSnapshots.OrderByDescending(item => item.CollectedAt).Select(item => item.MemoryTotalBytes > 0 ? (double?)item.MemoryUsedBytes * 100 / item.MemoryTotalBytes : null), memoryPercent, configuration.MemoryWarningPercent, cancellationToken);
        await UpdateThresholdAlertAsync(db, "system:memory", null, "Memory", memoryHigh, $"Memory usage remains above {configuration.MemoryWarningPercent}%.", cancellationToken);
        var diskHigh = await IsSustainedAsync(db.SystemMetricSnapshots.OrderByDescending(item => item.CollectedAt).Select(item => item.DiskUsagePercent), snapshot.DiskUsagePercent, configuration.DiskWarningPercent, cancellationToken);
        await UpdateThresholdAlertAsync(db, "system:disk", null, "Disk", diskHigh, $"Root filesystem usage remains above {configuration.DiskWarningPercent}%.", cancellationToken, snapshot.DiskUsagePercent is double disk && disk >= configuration.DiskCriticalPercent ? "Critical" : "Warning");
    }

    private static async Task<bool> IsSustainedAsync(IQueryable<double?> recentValues, double? current, int threshold, CancellationToken cancellationToken)
    {
        if (current is null || current < threshold) return false;
        var previous = await recentValues.Take(2).ToListAsync(cancellationToken);
        return previous.Count == 2 && previous.All(value => value >= threshold);
    }
    private async Task CheckProjectsAsync(ApplicationDbContext db, MonitoringConfiguration configuration, CancellationToken cancellationToken)
    {
        var projects = await db.Projects.Include(project => project.Components).Include(project => project.Domains).ToListAsync(cancellationToken);
        foreach (var project in projects)
        {
            if (!project.MonitoringOnly)
            {
                var journalBatch = await journal.ReadAsync(project.Id, project.RuntimeKey ?? project.Key, cancellationToken);
                foreach (var service in journalBatch.Services)
                {
                    var serviceNumber = service.ServiceName.Split('-').LastOrDefault()?.Split('.').FirstOrDefault();
                    if (!int.TryParse(serviceNumber, out var index) || index < 1 || index > project.Components.Count) continue;
                    db.ProjectServiceStatuses.Add(new ProjectServiceStatus
                    {
                        ProjectId = project.Id,
                        ComponentId = project.Components[index - 1].Id,
                        ServiceName = service.ServiceName,
                        Status = service.Status,
                        ProcessId = service.ProcessId,
                        RestartCount = service.RestartCount,
                        SafeDetails = service.SafeDetails,
                        CheckedAt = DateTimeOffset.UtcNow
                    });
                }
            }
            foreach (var component in project.Components)
            {
                if (string.IsNullOrWhiteSpace(component.HealthCheckUrl)) continue;
                var url = component.HealthCheckUrl;
                var checkedAt = DateTimeOffset.UtcNow;
                var timer = Stopwatch.StartNew();
                var check = new ProjectHealthCheck { ProjectId = project.Id, ComponentId = component.Id, HealthCheckUrl = url, CheckedAt = checkedAt };
                if (!IsProjectHealthUrl(project, url))
                {
                    check.Status = "Unavailable";
                    check.SafeError = "Health-check URL must use the configured project domain.";
                }
                else
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        using var response = await _healthClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                        timer.Stop();
                        check.HttpStatusCode = (int)response.StatusCode;
                        check.ResponseTimeMilliseconds = (int)Math.Min(timer.ElapsedMilliseconds, int.MaxValue);
                        check.Status = response.IsSuccessStatusCode ? "Healthy" : "Unhealthy";
                        check.SafeError = response.IsSuccessStatusCode ? null : $"Health endpoint returned HTTP {(int)response.StatusCode}.";
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
                    {
                        timer.Stop();
                        check.Status = "Unhealthy";
                        check.SafeError = ex is TaskCanceledException ? "Health endpoint timed out." : "Health endpoint could not be reached.";
                    }
                }
                db.ProjectHealthChecks.Add(check);
                await UpdateHealthAlertAsync(db, project, component.Id, component.Name, check.Status, configuration.HealthFailureThreshold, cancellationToken);
            }
            var latestDeployment = await db.DeploymentHistory.Where(item => item.ProjectId == project.Id)
                .OrderByDescending(item => item.OccurredAt).FirstOrDefaultAsync(cancellationToken);
            var deploymentFailed = latestDeployment is not null && (latestDeployment.Outcome == "Failed" || latestDeployment.Outcome == "RolledBack");
            await UpdateThresholdAlertAsync(db, $"project:{project.Id:N}:deployment", project.Id, "Deployment", deploymentFailed,
                deploymentFailed ? $"Latest deployment event {latestDeployment!.Stage} ended with {latestDeployment.Outcome}." : "Latest deployment completed successfully.", cancellationToken, "Critical");
            var now = DateTimeOffset.UtcNow;
            if (OperatingSystem.IsLinux() && !settings.GetValue<bool>("Deployment:LocalOnly") && !project.MonitoringOnly && project.Domains.Any(item => item.SslEnabled))
            {
                try
                {
                    var request = new ProjectCertificateStatusRequest(project.Id, project.RuntimeKey ?? project.Key, project.Domains.Select(ProjectDomainRules.ToRequest).ToArray());
                    var status = await helper.ReadDomainCertificatesAsync(request, cancellationToken);
                    if (status.Succeeded)
                        await ProjectCertificates.UpdateAsync(db, project.Id, project.Domains, status.Certificates ?? [], cancellationToken, preserveErrors: true);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Could not refresh certificate status for project {ProjectId}.", project.Id);
                }
            }
            var certificates = await db.SslCertificates.Where(item => item.ProjectId == project.Id).ToListAsync(cancellationToken);
            foreach (var certificate in certificates)
            {
                var expiry = certificate.ExpiresAt;
                var expiring = expiry is DateTimeOffset value && value <= now.AddDays(30);
                var summary = expiry is null ? "Certificate expiry is not available." : expiry < now ? "SSL certificate has expired." : $"SSL certificate expires on {expiry:yyyy-MM-dd}.";
                await UpdateThresholdAlertAsync(db, $"ssl:{certificate.Id:N}", project.Id, "SslExpiry", expiring, summary, cancellationToken,
                    expiry < now.AddDays(7) ? "Critical" : "Warning");
            }
        }
    }

    public static HttpClient CreateHealthClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
                    throw new HttpRequestException("Health check destination did not resolve to a public address.");
                Exception? lastError = null;
                foreach (var address in addresses)
                {
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException ex) { lastError = ex; socket.Dispose(); }
                }
                throw new HttpRequestException("Health check destination could not be reached.", lastError);
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var first = bytes[0]; var second = bytes[1];
            return first is not (0 or 10 or 127) && first < 224 &&
                !(first == 169 && second == 254) && !(first == 172 && second is >= 16 and <= 31) &&
                !(first == 192 && second == 168) && !(first == 100 && second is >= 64 and <= 127) &&
                !(first == 192 && second == 0) && !(first == 198 && second is 18 or 19 or 51) &&
                !(first == 203 && second == 0);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (bytes[0] & 0xE0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8);
        return false;
    }
    private static bool IsProjectHealthUrl(DeploymentProject project, string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) && (uri.IdnHost.Equals(project.Domain, StringComparison.OrdinalIgnoreCase) ||
        (project.ApiSubdomain is not null && uri.IdnHost.Equals(project.ApiSubdomain, StringComparison.OrdinalIgnoreCase)) || project.Domains.Any(domain => uri.IdnHost.Equals(domain.HostName, StringComparison.OrdinalIgnoreCase)));

    private static async Task UpdateHealthAlertAsync(ApplicationDbContext db, DeploymentProject project, Guid componentId, string componentName, string latestStatus, int threshold, CancellationToken cancellationToken)
    {
        var recent = await db.ProjectHealthChecks.Where(item => item.ProjectId == project.Id && item.ComponentId == componentId)
            .OrderByDescending(item => item.CheckedAt).Take(Math.Clamp(threshold - 1, 0, 19)).Select(item => item.Status).ToListAsync(cancellationToken);
        recent.Insert(0, latestStatus);
        var failed = recent.Count >= threshold && recent.All(status => status is "Unhealthy" or "Unavailable");
        await UpdateThresholdAlertAsync(db, $"project:{project.Id:N}:{componentId:N}:health", project.Id, "ApplicationHealth", failed,
            $"Project '{project.Name}' component '{componentName}' has repeated failed health checks.", cancellationToken);
    }

    private static async Task UpdateThresholdAlertAsync(ApplicationDbContext db, string key, Guid? projectId, string category, bool condition, string summary, CancellationToken cancellationToken, string severity = "Warning")
    {
        var alert = await db.MonitoringAlerts.FirstOrDefaultAsync(item => item.AlertKey == key && item.Status == "Active", cancellationToken);
        if (condition && alert is null)
        {
            alert = new MonitoringAlert { AlertKey = key, ProjectId = projectId, Category = category, Summary = summary, Severity = severity };
            db.MonitoringAlerts.Add(alert);
            db.MonitoringAlertEvents.Add(new MonitoringAlertEvent { Alert = alert, EventType = "Created", Details = summary });
        }
        else if (condition && alert is not null) {
            if (alert.Severity != "Critical" && severity == "Critical")
                db.MonitoringAlertEvents.Add(new MonitoringAlertEvent { AlertId = alert.Id, EventType = "Escalated", Details = summary });
            alert.UpdatedAt = DateTimeOffset.UtcNow; alert.Summary = summary; alert.Severity = severity; }
        else if (!condition && alert is not null)
        {
            alert.Status = "Resolved";
            alert.ResolvedAt = alert.UpdatedAt = DateTimeOffset.UtcNow;
            db.MonitoringAlertEvents.Add(new MonitoringAlertEvent { AlertId = alert.Id, EventType = "Recovered", Details = "The monitored condition returned below its configured threshold." });
        }
    }

    private static async Task RetainHistoryAsync(ApplicationDbContext db, int retentionDays, CancellationToken cancellationToken)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(retentionDays, 1, 365));
        await db.SystemMetricSnapshots.Where(item => item.CollectedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.ProjectMetricSnapshots.Where(item => item.CollectedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.ProjectHealthChecks.Where(item => item.CheckedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.ProjectServiceStatuses.Where(item => item.CheckedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.MonitoringAuditLogs.Where(item => item.OccurredAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _healthClient.Dispose();
        base.Dispose();
    }
}

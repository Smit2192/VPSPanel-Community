using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize(Roles = "Administrators")]
[EnableRateLimiting("monitoring-api")]
public sealed class MonitoringController(ApplicationDbContext db, ProjectJournalClient journal) : Controller
{
    [HttpGet("/Monitoring/System")]
    public async Task<IActionResult> System(CancellationToken cancellationToken)
    {
        ViewBag.RefreshSeconds = (await db.MonitoringConfigurations.AsNoTracking().FirstOrDefaultAsync(cancellationToken))?.DashboardRefreshSeconds ?? 30;
        return View();
    }

    [HttpGet("/Monitoring/Projects/{id:guid}")]
    public async Task<IActionResult> Project(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(item => item.Components).FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        ViewBag.Project = project;
        var health = await db.ProjectHealthChecks.Where(item => item.ProjectId == id).OrderByDescending(item => item.CheckedAt).Take(30).ToListAsync(cancellationToken);
        ViewBag.Health = health;
        ViewBag.Certificates = await db.SslCertificates.Where(item => item.ProjectId == id).OrderBy(item => item.ExpiresAt).ToListAsync(cancellationToken);
        ViewBag.Services = await db.ProjectServiceStatuses.Where(item => item.ProjectId == id).OrderByDescending(item => item.CheckedAt).Take(20).ToListAsync(cancellationToken);
        ViewBag.Alerts = await db.MonitoringAlerts.Where(item => item.ProjectId == id && item.Status == "Active").OrderByDescending(item => item.UpdatedAt).ToListAsync(cancellationToken);
        ViewBag.Deployments = await db.DeploymentHistory.Where(item => item.ProjectId == id).OrderByDescending(item => item.OccurredAt).Take(10).ToListAsync(cancellationToken);
        var latest = await db.ProjectHealthChecks.Where(item => item.ProjectId == id).OrderByDescending(item => item.CheckedAt).FirstOrDefaultAsync(cancellationToken);
        var latestByComponent = health.GroupBy(item => item.ComponentId).Select(group => group.First()).ToList();
        ViewBag.ProjectStatus = latestByComponent.Count == 0 ? "Unknown" : latestByComponent.All(item => item.Status == "Healthy") ? "Healthy" : latestByComponent.Any(item => item.Status == "Healthy") ? "Degraded" : latestByComponent.Any(item => item.Status == "Unhealthy") ? "Unhealthy" : "Unknown";
        ViewBag.LastSuccessfulCheck = await db.ProjectHealthChecks.Where(item => item.ProjectId == id && item.Status == "Healthy").OrderByDescending(item => item.CheckedAt).Select(item => (DateTimeOffset?)item.CheckedAt).FirstOrDefaultAsync(cancellationToken);
        return View(project);
    }

    [HttpGet("/Monitoring/Projects/{id:guid}/Logs")]
    public async Task<IActionResult> Logs(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(item => item.Components).FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        return project is null ? NotFound() : View(project);
    }

    [HttpGet("/Monitoring/Alerts")]
    public async Task<IActionResult> Alerts(CancellationToken cancellationToken) => View(await db.MonitoringAlerts.OrderBy(item => item.Status == "Active" ? 0 : 1).ThenByDescending(item => item.UpdatedAt).Take(200).ToListAsync(cancellationToken));

    [HttpPost("/Monitoring/Alerts/{id:guid}/Acknowledge"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Acknowledge(Guid id, CancellationToken cancellationToken)
    {
        var alert = await db.MonitoringAlerts.FirstOrDefaultAsync(item => item.Id == id && item.Status == "Active", cancellationToken);
        if (alert is not null && alert.AcknowledgedAt is null)
        {
            alert.AcknowledgedAt = DateTimeOffset.UtcNow;
            alert.UpdatedAt = alert.AcknowledgedAt.Value;
            db.MonitoringAlertEvents.Add(new MonitoringAlertEvent { AlertId = id, EventType = "Acknowledged", Details = "Acknowledged by an administrator." });
            db.MonitoringAuditLogs.Add(new MonitoringAuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), ProjectId = alert.ProjectId, Action = "Alert.Acknowledged", Details = alert.Category });
            await db.SaveChangesAsync(cancellationToken);
        }
        return RedirectToAction(nameof(Alerts));
    }

    [HttpGet("/Monitoring/Settings")]
    public async Task<IActionResult> Settings(CancellationToken cancellationToken)
    {
        var configuration = await db.MonitoringConfigurations.FirstOrDefaultAsync(cancellationToken) ?? new MonitoringConfiguration();
        return View(MonitoringSettingsInput.From(configuration));
    }

    [HttpPost("/Monitoring/Settings"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(MonitoringSettingsInput input, CancellationToken cancellationToken)
    {
        if (input.DiskCriticalPercent < input.DiskWarningPercent) ModelState.AddModelError(nameof(input.DiskCriticalPercent), "Critical disk threshold must be at or above the warning threshold.");
        if (!ModelState.IsValid) return View(input);
        var configuration = await db.MonitoringConfigurations.FirstOrDefaultAsync(cancellationToken);
        if (configuration is null) db.MonitoringConfigurations.Add(configuration = new MonitoringConfiguration());
        configuration.CollectionIntervalSeconds = input.CollectionIntervalSeconds;
        configuration.HealthCheckIntervalSeconds = input.HealthCheckIntervalSeconds;
        configuration.DashboardRefreshSeconds = input.DashboardRefreshSeconds;
        configuration.HistoryRetentionDays = input.HistoryRetentionDays;
        configuration.CpuWarningPercent = input.CpuWarningPercent;
        configuration.MemoryWarningPercent = input.MemoryWarningPercent;
        configuration.DiskWarningPercent = input.DiskWarningPercent;
        configuration.DiskCriticalPercent = input.DiskCriticalPercent;
        configuration.HealthFailureThreshold = input.HealthFailureThreshold;
        db.MonitoringAuditLogs.Add(new MonitoringAuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Monitoring.SettingsUpdated" });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = "Monitoring settings saved.";
        return RedirectToAction(nameof(Settings));
    }

    [HttpGet("/api/monitoring/system")]
    public async Task<IActionResult> SystemData([FromQuery] string range = "1h", CancellationToken cancellationToken = default)
    {
        var duration = range switch { "1h" => TimeSpan.FromHours(1), "24h" => TimeSpan.FromHours(24), "7d" => TimeSpan.FromDays(7), "30d" => TimeSpan.FromDays(30), _ => (TimeSpan?)null };
        if (duration is null) return BadRequest(new { error = "Range must be one of 1h, 24h, 7d, or 30d." });
        var config = await db.MonitoringConfigurations.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var from = DateTimeOffset.UtcNow - duration.Value;
        var query = db.SystemMetricSnapshots.AsNoTracking().Where(item => item.CollectedAt >= from);
        var latest = await query.OrderByDescending(item => item.CollectedAt).FirstOrDefaultAsync(cancellationToken);
        var bucketSeconds = Math.Max(1, (int)Math.Ceiling(duration.Value.TotalSeconds / 500));
        var points = await query.GroupBy(item => EF.Functions.DateDiffSecond(from, item.CollectedAt) / bucketSeconds)
            .OrderBy(group => group.Key)
            .Select(group => new SystemMetricSnapshot
            {
                CollectedAt = group.Max(item => item.CollectedAt),
                CpuUsagePercent = group.Average(item => item.CpuUsagePercent),
                MemoryUsedBytes = (long?)group.Average(item => (double?)item.MemoryUsedBytes),
                MemoryTotalBytes = (long?)group.Average(item => (double?)item.MemoryTotalBytes),
                DiskUsedBytes = (long?)group.Average(item => (double?)item.DiskUsedBytes),
                DiskAvailableBytes = (long?)group.Average(item => (double?)item.DiskAvailableBytes),
                DiskTotalBytes = (long?)group.Average(item => (double?)item.DiskTotalBytes),
                DiskUsagePercent = group.Average(item => item.DiskUsagePercent),
                DiskReadBytesPerSecond = group.Average(item => item.DiskReadBytesPerSecond),
                DiskWriteBytesPerSecond = group.Average(item => item.DiskWriteBytesPerSecond),
                DiskUtilizationPercent = group.Average(item => item.DiskUtilizationPercent),
                NetworkReceiveBytesPerSecond = group.Average(item => item.NetworkReceiveBytesPerSecond),
                NetworkSendBytesPerSecond = group.Average(item => item.NetworkSendBytesPerSecond),
                UptimeSeconds = (long?)group.Average(item => (double?)item.UptimeSeconds),
                LoadAverage1 = group.Average(item => item.LoadAverage1),
                LoadAverage5 = group.Average(item => item.LoadAverage5),
                LoadAverage15 = group.Average(item => item.LoadAverage15)
            }).Take(500).ToListAsync(cancellationToken);
        var stale = latest is null || DateTimeOffset.UtcNow - latest.CollectedAt > TimeSpan.FromSeconds(Math.Max(120, (config?.CollectionIntervalSeconds ?? 60) * 3));
        var reason = latest?.CollectionError ?? (latest is null ? "No system metrics have been collected yet." : null);
        return Ok(new SystemMetricsResponse(latest, latest?.CollectedAt, stale, reason, points));
    }

    [HttpGet("/api/monitoring/alerts")]
    public async Task<IActionResult> AlertData(CancellationToken cancellationToken) => Ok(await db.MonitoringAlerts.AsNoTracking().Where(alert => alert.Status == "Active").OrderByDescending(alert => alert.UpdatedAt).Take(5).Select(alert => new { alert.Id, alert.ProjectId, alert.Category, alert.Severity, alert.Summary, alert.UpdatedAt }).ToListAsync(cancellationToken));

    [HttpGet("/api/monitoring/projects/{id:guid}")]
    public async Task<IActionResult> ProjectData(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        var health = await db.ProjectHealthChecks.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.CheckedAt).Take(100).ToListAsync(cancellationToken);
        var metrics = await db.ProjectMetricSnapshots.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.CollectedAt).Take(100).ToListAsync(cancellationToken);
        var services = await db.ProjectServiceStatuses.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.CheckedAt).Take(50).ToListAsync(cancellationToken);
        var deployments = await db.DeploymentHistory.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.OccurredAt).Take(30).ToListAsync(cancellationToken);
        var alerts = await db.MonitoringAlerts.AsNoTracking().Where(item => item.ProjectId == id && item.Status == "Active").OrderByDescending(item => item.UpdatedAt).ToListAsync(cancellationToken);
        var latest = health.FirstOrDefault();
        return Ok(new ProjectMonitoringResponse(id, project.Name, latest?.Status ?? "Unknown", health.FirstOrDefault(item => item.Status == "Healthy")?.CheckedAt, health, metrics, services, deployments, alerts));
    }

    [HttpGet("/api/monitoring/projects/{id:guid}/logs/stream"), EnableRateLimiting("monitoring-streams")]
    public async Task StreamLogs(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) { Response.StatusCode = 404; return; }
        db.MonitoringAuditLogs.Add(new MonitoringAuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), ProjectId = id, Action = "Logs.StreamOpened" });
        await db.SaveChangesAsync(cancellationToken);
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers["X-Accel-Buffering"] = "no";
        var seen = new HashSet<string>();
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        while (!cancellationToken.IsCancellationRequested && DateTimeOffset.UtcNow < expiresAt)
        {
            var batch = project.MonitoringOnly
                ? new ProjectLogBatch(false, "Existing sites provide HTTPS monitoring only. Journal logs require a panel-managed local service.", [])
                : await journal.ReadAsync(project.Id, project.RuntimeKey ?? project.Key, cancellationToken);
            if (!batch.Available)
            {
                await Response.WriteAsync("event: unavailable\ndata: " + global::System.Text.Json.JsonSerializer.Serialize(new { message = batch.Message }) + "\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
                return;
            }
            await Response.WriteAsync("event: ready\ndata: {}\n\n", cancellationToken);
            foreach (var entry in batch.Entries)
            {
                if (!seen.Add(entry.Cursor)) continue;
                await Response.WriteAsync("event: log\ndata: " + global::System.Text.Json.JsonSerializer.Serialize(entry, new global::System.Text.Json.JsonSerializerOptions(global::System.Text.Json.JsonSerializerDefaults.Web)) + "\n\n", cancellationToken);
            }
            // Bound memory per stream. Older entries may reappear after this reset.
            if (seen.Count > 2000) seen.Clear();
            await Response.Body.FlushAsync(cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }
}

public sealed class MonitoringSettingsInput
{
    [Range(15, 3600)] public int CollectionIntervalSeconds { get; set; } = 60;
    [Range(15, 3600)] public int HealthCheckIntervalSeconds { get; set; } = 60;
    [Range(10, 300)] public int DashboardRefreshSeconds { get; set; } = 30;
    [Range(1, 365)] public int HistoryRetentionDays { get; set; } = 30;
    [Range(1, 100)] public int CpuWarningPercent { get; set; } = 85;
    [Range(1, 100)] public int MemoryWarningPercent { get; set; } = 85;
    [Range(1, 100)] public int DiskWarningPercent { get; set; } = 85;
    [Range(1, 100)] public int DiskCriticalPercent { get; set; } = 95;
    [Range(1, 20)] public int HealthFailureThreshold { get; set; } = 3;
    public static MonitoringSettingsInput From(MonitoringConfiguration value) => new()
    {
        CollectionIntervalSeconds = value.CollectionIntervalSeconds, HealthCheckIntervalSeconds = value.HealthCheckIntervalSeconds,
        DashboardRefreshSeconds = value.DashboardRefreshSeconds, HistoryRetentionDays = value.HistoryRetentionDays,
        CpuWarningPercent = value.CpuWarningPercent, MemoryWarningPercent = value.MemoryWarningPercent,
        DiskWarningPercent = value.DiskWarningPercent, DiskCriticalPercent = value.DiskCriticalPercent,
        HealthFailureThreshold = value.HealthFailureThreshold
    };
}

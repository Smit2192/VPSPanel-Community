using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.Models;

public sealed class SystemMetricSnapshot
{
    public long Id { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public double? CpuUsagePercent { get; set; }
    public long? MemoryUsedBytes { get; set; }
    public long? MemoryTotalBytes { get; set; }
    public long? DiskUsedBytes { get; set; }
    public long? DiskAvailableBytes { get; set; }
    public long? DiskTotalBytes { get; set; }
    public double? DiskUsagePercent { get; set; }
    public double? DiskReadBytesPerSecond { get; set; }
    public double? DiskWriteBytesPerSecond { get; set; }
    public double? DiskUtilizationPercent { get; set; }
    public double? NetworkReceiveBytesPerSecond { get; set; }
    public double? NetworkSendBytesPerSecond { get; set; }
    public long? UptimeSeconds { get; set; }
    public double? LoadAverage1 { get; set; }
    public double? LoadAverage5 { get; set; }
    public double? LoadAverage15 { get; set; }
    [MaxLength(1000)] public string? CollectionError { get; set; }
}

public sealed class ProjectMetricSnapshot
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ComponentId { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public double? CpuUsagePercent { get; set; }
    public long? MemoryUsedBytes { get; set; }
    public int? ProcessId { get; set; }
    public int? RestartCount { get; set; }
    [MaxLength(30)] public string MeasurementStatus { get; set; } = "Unavailable";
    public DeploymentProject Project { get; set; } = null!;
}

public sealed class ProjectHealthCheck
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ComponentId { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    [MaxLength(30)] public string Status { get; set; } = "Unknown";
    public int? HttpStatusCode { get; set; }
    public int? ResponseTimeMilliseconds { get; set; }
    [MaxLength(2048)] public string? HealthCheckUrl { get; set; }
    [MaxLength(1000)] public string? SafeError { get; set; }
    public DeploymentProject Project { get; set; } = null!;
}

public sealed class MonitoringConfiguration
{
    public int Id { get; set; }
    public int MaxArtifactMiB { get; set; } = ArtifactSizeLimits.DefaultMiB;
    public int CollectionIntervalSeconds { get; set; } = 60;
    public int HealthCheckIntervalSeconds { get; set; } = 60;
    public int DashboardRefreshSeconds { get; set; } = 30;
    public int HistoryRetentionDays { get; set; } = 30;
    public int CpuWarningPercent { get; set; } = 85;
    public int MemoryWarningPercent { get; set; } = 85;
    public int DiskWarningPercent { get; set; } = 85;
    public int DiskCriticalPercent { get; set; } = 95;
    public int HealthFailureThreshold { get; set; } = 3;
    public DateTimeOffset? LastSystemCollectionAt { get; set; }
    public DateTimeOffset? LastHealthCheckAt { get; set; }
    public DateTimeOffset? LastCleanupAt { get; set; }
    [MaxLength(1000)] public string? LastCollectorError { get; set; }
}

public sealed class MonitoringAlert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(200)] public required string AlertKey { get; set; }
    public Guid? ProjectId { get; set; }
    [MaxLength(40)] public required string Category { get; set; }
    [MaxLength(20)] public string Severity { get; set; } = "Warning";
    [MaxLength(30)] public string Status { get; set; } = "Active";
    [MaxLength(500)] public required string Summary { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DeploymentProject? Project { get; set; }
}

public sealed class MonitoringAlertEvent
{
    public long Id { get; set; }
    public Guid AlertId { get; set; }
    [MaxLength(30)] public required string EventType { get; set; }
    [MaxLength(1000)] public string? Details { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public MonitoringAlert Alert { get; set; } = null!;
}

public sealed class ProjectServiceStatus
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ComponentId { get; set; }
    [MaxLength(100)] public required string ServiceName { get; set; }
    [MaxLength(30)] public string Status { get; set; } = "Unknown";
    public int? ProcessId { get; set; }
    public int? RestartCount { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    [MaxLength(1000)] public string? SafeDetails { get; set; }
    public DeploymentProject Project { get; set; } = null!;
}

public sealed class MonitoringAuditLog
{
    public long Id { get; set; }
    [MaxLength(450)] public string? ActorUserId { get; set; }
    public Guid? ProjectId { get; set; }
    [MaxLength(80)] public required string Action { get; set; }
    [MaxLength(1000)] public string? Details { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

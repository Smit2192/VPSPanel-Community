using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.Services;

// Closed operations for a future local Ubuntu collector. Requests intentionally
// contain no executable, command-line, or filesystem path field.
public enum MonitoringOperation
{
    GetManagedServiceStatuses,
    GetProjectProcessMetrics,
    ReadProjectLogs
}

public enum MonitoringLogSource
{
    Application,
    SystemdJournal,
    Deployment,
    Provisioning,
    NginxAccess,
    NginxError,
    PhpFpm,
    HealthChecks
}

public sealed record RestrictedMonitoringRequest(
    [property: Required] Guid RequestId,
    [property: Required] Guid ProjectId,
    [property: Required, RegularExpression("^[a-z0-9](?:[a-z0-9-]{0,48}[a-z0-9])?$")] string ProjectKey,
    [property: Required] MonitoringOperation Operation,
    Guid? ComponentId,
    MonitoringLogSource? LogSource,
    [property: Range(1, 1000)] int MaximumLines = 200,
    DateTimeOffset? Since = null);

public sealed record RestrictedMonitoringLogEntry(DateTimeOffset Timestamp, string? Level, string Source, string Message);

public sealed record RestrictedMonitoringResult(
    bool Available,
    DateTimeOffset CollectedAt,
    string? Status,
    double? CpuUsagePercent,
    long? MemoryUsedBytes,
    int? ProcessId,
    int? RestartCount,
    IReadOnlyList<RestrictedMonitoringLogEntry> LogEntries,
    string? SafeMessage);

public interface IRestrictedMonitoringHelperClient
{
    Task<RestrictedMonitoringResult> ExecuteAsync(RestrictedMonitoringRequest request, CancellationToken cancellationToken);
}

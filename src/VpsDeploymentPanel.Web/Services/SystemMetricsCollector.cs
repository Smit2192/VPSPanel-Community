using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public interface ISystemMetricsCollector
{
    Task<SystemMetricSnapshot> CollectAsync(CancellationToken cancellationToken);
}

// Reads a fixed set of Linux procfs counters. It never invokes a shell or reads project files.
public sealed class ProcfsSystemMetricsCollector : ISystemMetricsCollector
{
    private readonly object _sync = new();
    private long? _previousCpuTotal;
    private long? _previousCpuIdle;
    private long? _previousNetworkReceive;
    private long? _previousNetworkSend;
    private long? _previousDiskReadBytes;
    private long? _previousDiskWriteBytes;
    private long? _previousDiskIoMilliseconds;
    private int _previousDiskDeviceCount;
    private DateTimeOffset? _previousAt;

    public Task<SystemMetricSnapshot> CollectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = new SystemMetricSnapshot { CollectedAt = DateTimeOffset.UtcNow };
        if (!OperatingSystem.IsLinux())
        {
            snapshot.CollectionError = "Linux procfs metrics are unavailable on this host.";
            return Task.FromResult(snapshot);
        }

        try
        {
            var cpu = ReadCpu();
            var memory = ReadMemory();
            var network = ReadNetwork();
            var disk = ReadDiskCounters();
            var uptimeParts = File.ReadAllText("/proc/uptime").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var loadParts = File.ReadAllText("/proc/loadavg").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            snapshot.UptimeSeconds = (long)double.Parse(uptimeParts[0], CultureInfo.InvariantCulture);
            snapshot.LoadAverage1 = double.Parse(loadParts[0], CultureInfo.InvariantCulture);
            snapshot.LoadAverage5 = double.Parse(loadParts[1], CultureInfo.InvariantCulture);
            snapshot.LoadAverage15 = double.Parse(loadParts[2], CultureInfo.InvariantCulture);
            snapshot.MemoryUsedBytes = memory.Total - memory.Available;
            snapshot.MemoryTotalBytes = memory.Total;
            var root = new DriveInfo("/");
            if (root.IsReady)
            {
                snapshot.DiskTotalBytes = root.TotalSize;
                snapshot.DiskAvailableBytes = root.AvailableFreeSpace;
                snapshot.DiskUsedBytes = root.TotalSize - root.AvailableFreeSpace;
                snapshot.DiskUsagePercent = root.TotalSize > 0 ? snapshot.DiskUsedBytes * 100d / root.TotalSize : null;
            }

            var now = DateTimeOffset.UtcNow;
            lock (_sync)
            {
                if (_previousCpuTotal is long previousTotal && _previousCpuIdle is long previousIdle)
                {
                    var totalDelta = cpu.Total - previousTotal;
                    var idleDelta = cpu.Idle - previousIdle;
                    if (totalDelta > 0) snapshot.CpuUsagePercent = Math.Clamp((totalDelta - idleDelta) * 100d / totalDelta, 0, 100);
                }
                if (_previousAt is DateTimeOffset previousAt)
                {
                    var seconds = (now - previousAt).TotalSeconds;
                    if (seconds > 0)
                    {
                        if (_previousNetworkReceive is long rx) snapshot.NetworkReceiveBytesPerSecond = Math.Max(0, network.Receive - rx) / seconds;
                        if (_previousNetworkSend is long tx) snapshot.NetworkSendBytesPerSecond = Math.Max(0, network.Send - tx) / seconds;
                        if (_previousDiskReadBytes is long read) snapshot.DiskReadBytesPerSecond = Math.Max(0, disk.ReadBytes - read) / seconds;
                        if (_previousDiskWriteBytes is long write) snapshot.DiskWriteBytesPerSecond = Math.Max(0, disk.WriteBytes - write) / seconds;
                        if (_previousDiskIoMilliseconds is long io) snapshot.DiskUtilizationPercent = disk.DeviceCount > 0 ? Math.Clamp((disk.IoMilliseconds - io) * 100d / (seconds * 1000 * Math.Max(1, (_previousDiskDeviceCount + disk.DeviceCount) / 2d)), 0, 100) : null;
                    }
                }
                _previousCpuTotal = cpu.Total;
                _previousCpuIdle = cpu.Idle;
                _previousNetworkReceive = network.Receive;
                _previousNetworkSend = network.Send;
                _previousDiskReadBytes = disk.ReadBytes;
                _previousDiskWriteBytes = disk.WriteBytes;
                _previousDiskIoMilliseconds = disk.IoMilliseconds;
                _previousDiskDeviceCount = disk.DeviceCount;
                _previousAt = now;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException or ArgumentException)
        {
            snapshot.CollectionError = "Linux system metrics could not be read.";
        }
        return Task.FromResult(snapshot);
    }

    private static (long Total, long Idle) ReadCpu()
    {
        var fields = File.ReadLines("/proc/stat").First(line => line.StartsWith("cpu ", StringComparison.Ordinal)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(value => long.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        return (fields.Take(8).Sum(), fields[3] + (fields.Length > 4 ? fields[4] : 0));
    }

    private static (long Total, long Available) ReadMemory()
    {
        var values = File.ReadLines("/proc/meminfo").Select(line => line.Split(':', 2)).Where(parts => parts.Length == 2).ToDictionary(parts => parts[0], parts => long.Parse(parts[1].Trim().Split(' ')[0], CultureInfo.InvariantCulture) * 1024);
        return (values["MemTotal"], values.GetValueOrDefault("MemAvailable", values.GetValueOrDefault("MemFree")));
    }

    private static (long ReadBytes, long WriteBytes, long IoMilliseconds, int DeviceCount) ReadDiskCounters()
    {
        long reads = 0, writes = 0, busy = 0;
        var deviceCount = 0;
        foreach (var directory in Directory.EnumerateDirectories("/sys/block"))
        {
            var name = Path.GetFileName(directory);
            if (name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-')) continue;
            var slavesDirectory = Path.Combine(directory, "slaves");
            if (Directory.Exists(slavesDirectory) && Directory.EnumerateFileSystemEntries(slavesDirectory).Any()) continue;
            var fields = File.ReadAllText(Path.Combine(directory, "stat")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 10) continue;
            reads += long.Parse(fields[2], CultureInfo.InvariantCulture) * 512;
            writes += long.Parse(fields[6], CultureInfo.InvariantCulture) * 512;
            busy += long.Parse(fields[9], CultureInfo.InvariantCulture);
            deviceCount++;
        }
        return (reads, writes, busy, deviceCount);
    }
    private static (long Receive, long Send) ReadNetwork()
    {
        long receive = 0, send = 0;
        foreach (var line in File.ReadLines("/proc/net/dev").Skip(2))
        {
            var halves = line.Split(':', 2);
            if (halves.Length != 2 || halves[0].Trim() == "lo") continue;
            var fields = halves[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 9) continue;
            receive += long.Parse(fields[0], CultureInfo.InvariantCulture);
            send += long.Parse(fields[8], CultureInfo.InvariantCulture);
        }
        return (receive, send);
    }
}

public sealed class MonitoringCollectorOptions
{
    public int DefaultRefreshSeconds { get; set; } = 30;
    public int MaximumHistoryPoints { get; set; } = 500;
    public int MaximumStreamSeconds { get; set; } = 300;
}

public sealed record SystemMetricsResponse(SystemMetricSnapshot? Latest, DateTimeOffset? LastUpdatedAt, bool IsStale, string? UnavailableReason, IReadOnlyList<SystemMetricSnapshot> Points);
public sealed record ProjectMonitoringResponse(Guid ProjectId, string ProjectName, string Status, DateTimeOffset? LastSuccessfulCheck, IReadOnlyList<ProjectHealthCheck> HealthChecks, IReadOnlyList<ProjectMetricSnapshot> Metrics, IReadOnlyList<ProjectServiceStatus> Services, IReadOnlyList<DeploymentHistory> RecentDeployments, IReadOnlyList<MonitoringAlert> Alerts);

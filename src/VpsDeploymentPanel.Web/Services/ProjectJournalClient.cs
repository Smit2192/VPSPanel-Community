using System.Diagnostics;
using System.Text.Json;
namespace VpsDeploymentPanel.Web.Services;
public sealed record ProjectLogLine(string Cursor, string Timestamp, string Source, string Message);
public sealed record ProjectServiceLine(string ServiceName, string Status, int? ProcessId, int? RestartCount, string? SafeDetails);
public sealed record ProjectLogBatch(bool Available, string? Message, List<ProjectLogLine> Entries)
{
    public List<ProjectServiceLine> Services { get; init; } = [];
}
public sealed class ProjectJournalClient
{
    public async Task<ProjectLogBatch> ReadAsync(Guid projectId, string projectKey, CancellationToken token)
    {
        var unavailable = new ProjectLogBatch(false, "Install the bundled restricted monitoring helper on this Ubuntu VPS to read managed project journals.", []);
        if (!OperatingSystem.IsLinux()) return unavailable;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var start = new ProcessStartInfo("/usr/bin/sudo") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add("-n"); start.ArgumentList.Add("/usr/local/sbin/vps-panel-monitoring-helper");
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { projectId, projectKey }).AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            var json = await output; await error;
            return process.ExitCode == 0 ? JsonSerializer.Deserialize<ProjectLogBatch>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? unavailable : unavailable;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return unavailable; }
        finally { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } }
    }
}

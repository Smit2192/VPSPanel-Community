using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;

namespace VpsDeploymentPanel.Web.Services;

public sealed class HelperInvocationException(string message) : Exception(message);

public sealed class ProcessProvisioningHelperClient(IConfiguration configuration, ILogger<ProcessProvisioningHelperClient> logger) : IProvisioningHelperClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public async Task<ProvisioningResult> SubmitAsync(ProvisioningRequest request, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
            return new(false, "Helper unavailable", "linux-required", "The privileged provisioning helper runs on Linux only.");

        var helperPath = configuration["Provisioning:HelperPath"] ?? "/usr/local/sbin/vps-panel-helper";
        if (!Path.IsPathFullyQualified(helperPath))
            return new(false, "Helper unavailable", "invalid-helper-path", "The provisioning helper path must be absolute.");

        var startInfo = new ProcessStartInfo("/usr/bin/sudo")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add(helperPath);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return new(false, "Helper unavailable", "helper-start-failed", "The provisioning helper could not be started.");

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, request, JsonOptions, cancellationToken);
            await process.StandardInput.FlushAsync(cancellationToken);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken);
            var output = await outputTask;
            _ = await errorTask;
            if (process.ExitCode != 0)
            {
                var safeError = (await errorTask).Trim();
                logger.LogWarning("Provisioning helper exited with code {ExitCode}. sudo/helper stderr: {HelperError}", process.ExitCode, safeError.Length > 1200 ? safeError[..1200] : safeError);
                return new(false, "Helper unavailable", "helper-exit-failed", "The panel could not invoke the VPS helper. Check the panel service journal and sudoers configuration.");
            }

            var result = JsonSerializer.Deserialize<ProvisioningResult>(output, JsonOptions);
            if (result is null) logger.LogWarning("Provisioning helper returned an empty or invalid response.");
            else if (!result.Succeeded) logger.LogWarning("Provisioning helper rejected request at {Stage} ({ErrorCode}): {SafeMessage}", result.Stage, result.ErrorCode, result.SafeMessage);
            return result ?? new(false, "Helper failed", "invalid-helper-response", "The VPS provisioning helper returned an invalid response.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not invoke the VPS provisioning helper at {HelperPath}.", helperPath);
            return new(false, "Helper unavailable", "helper-unavailable", "The VPS provisioning helper could not be reached. Check the panel service journal.");
        }
    }

    public async Task<ProjectDeletionResult> DeleteProjectAsync(ProjectDeletionRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectDeletionResult>(result, JsonOptions)
            ?? new(false, "Helper failed", "invalid-helper-response", "The VPS helper returned an invalid response.", null);
    }

    public async Task<ProvisioningResult> DeployArtifactAsync(ProjectArtifactRequest request, CancellationToken cancellationToken)
    {
        var output = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(output, JsonOptions)
            ?? new(false, "Deployment failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProvisioningResult> BuildServerArtifactAsync(ServerBuildRequest request, CancellationToken cancellationToken)
    {
        var output = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(output, JsonOptions)
            ?? new(false, "Server build failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProvisioningResult> RollbackProjectAsync(ProjectRollbackRequest request, CancellationToken cancellationToken)
    {
        var output = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(output, JsonOptions)
            ?? new(false, "Rollback failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProjectDiskUsageResult> ProjectDiskUsageAsync(ProjectDiskUsageRequest request, CancellationToken cancellationToken)
    {
        var output = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectDiskUsageResult>(output, JsonOptions)
            ?? new(false, "Disk usage unavailable", "invalid-helper-response", "The VPS helper returned an invalid response.", null);
    }

    public async Task<ProjectServiceControlResult> ControlProjectAsync(ProjectServiceControlRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectServiceControlResult>(result, JsonOptions)
            ?? new(false, "Helper failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProjectPackagesResult> ReadProjectPackagesAsync(ProjectPackagesRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectPackagesResult>(result, JsonOptions)
            ?? new(false, "Helper failed", "invalid-helper-response", "The VPS helper returned an invalid response.", []);
    }

    public async Task<ProvisioningResult> ConfigureDomainsAsync(ProjectDomainsRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Helper failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProvisioningResult> ReconfigureProjectAsync(ProjectReconfigurationRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Helper failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProvisioningResult> ReadDomainCertificatesAsync(ProjectCertificateStatusRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Helper failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProjectFilesResult> ReadProjectFilesAsync(ProjectFilesRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectFilesResult>(result, JsonOptions)
            ?? new(false, "Files unavailable", "invalid-helper-response", "The VPS helper returned an invalid response.", null, null, false);
    }

    public async Task<ProjectFileSaveResult> SaveProjectFileAsync(ProjectFileSaveRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectFileSaveResult>(result, JsonOptions)
            ?? new(false, "Save failed", "invalid-helper-response", "The VPS helper returned an invalid response.", null);
    }

    public async Task<DatabaseInventoryResult> DatabaseInventoryAsync(DatabaseInventoryRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<DatabaseInventoryResult>(result, JsonOptions)
            ?? new(false, "Database inventory unavailable", "invalid-helper-response", "The VPS helper returned an invalid response.", null);
    }

    public async Task<ProvisioningResult> SetupDatabaseAsync(DatabaseSetupRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Database setup unavailable", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProjectDatabaseCreateResult> CreateProjectDatabaseAsync(ProjectDatabaseCreateRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProjectDatabaseCreateResult>(result, JsonOptions)
            ?? new(false, "Database creation failed", "invalid-helper-response", "The VPS helper returned an invalid response.", null, null, null);
    }

    public async Task<ProvisioningResult> ConfigureDatabaseAccessAsync(ProjectDatabaseAccessRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Database access update failed", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ComposeProfilesResult> ReadComposeProfilesAsync(CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(new ComposeProfilesRequest(), cancellationToken);
        return JsonSerializer.Deserialize<ComposeProfilesResult>(result, JsonOptions)
            ?? new(false, "The VPS helper returned an invalid response.", null);
    }

    public async Task<ProvisioningResult> StartComposeDeploymentAsync(ComposeDeployRequest request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Deployment could not start", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ProvisioningResult> ActivateManagedComposeAsync(ManagedComposeActivation request, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Starting Compose release", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    public async Task<ManagedComposeStatusResult> ReadManagedComposeStatusAsync(Guid profileId, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(new ManagedComposeStatusRequest(profileId), cancellationToken);
        return JsonSerializer.Deserialize<ManagedComposeStatusResult>(result, JsonOptions)
            ?? new(false, "The VPS helper returned an invalid response.", null);
    }

    public async Task<ProvisioningResult> DeleteManagedComposeAsync(Guid profileId, CancellationToken cancellationToken)
    {
        var result = await InvokeAsync(new ManagedComposeDeleteRequest(profileId), cancellationToken);
        return JsonSerializer.Deserialize<ProvisioningResult>(result, JsonOptions)
            ?? new(false, "Deleting Compose stack", "invalid-helper-response", "The VPS helper returned an invalid response.");
    }

    private async Task<string> InvokeAsync<T>(T request, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux()) throw new HelperInvocationException("The privileged VPS helper runs on Linux only.");
        var helperPath = configuration["Provisioning:HelperPath"] ?? "/usr/local/sbin/vps-panel-helper";
        if (!Path.IsPathFullyQualified(helperPath)) throw new HelperInvocationException("The configured VPS helper path must be absolute.");
        if (!File.Exists(helperPath)) throw new HelperInvocationException("Install the restricted VPS helper and its sudo rule for the panel service account.");
        var startInfo = new ProcessStartInfo("/usr/bin/sudo") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        startInfo.ArgumentList.Add("-n"); startInfo.ArgumentList.Add(helperPath);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start()) throw new HelperInvocationException("The VPS helper could not be started. Check its installation and the panel service journal.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            logger.LogError(ex, "Could not start the restricted VPS helper process.");
            throw new HelperInvocationException("The VPS helper launcher could not start. Check that sudo is installed and the helper is executable.");
        }
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, request, JsonOptions, cancellationToken);
            await process.StandardInput.FlushAsync(cancellationToken);
        }
        catch (IOException)
        {
            // sudo may reject the command before the request is written.
            logger.LogWarning("VPS helper input closed before the request was accepted.");
        }
        finally { process.StandardInput.Close(); }
        await process.WaitForExitAsync(cancellationToken);
        var output = await outputTask;
        _ = await errorTask;
        if (process.ExitCode != 0)
        {
            logger.LogWarning("Restricted VPS helper exited with code {ExitCode} at {HelperPath}.", process.ExitCode, helperPath);
            throw new HelperInvocationException("The panel could not invoke the VPS helper. Check the exact passwordless sudo rule for the panel service account and the panel service journal.");
        }
        try { using var document = JsonDocument.Parse(output); }
        catch (JsonException)
        {
            logger.LogWarning("Restricted VPS helper returned an invalid JSON response.");
            throw new HelperInvocationException("The VPS helper returned an invalid response. Check the installed helper version and panel service journal.");
        }
        return output;
    }
}

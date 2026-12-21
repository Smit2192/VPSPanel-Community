using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class ProvisioningQueueWorker(IServiceScopeFactory scopes, IProvisioningHelperClient helper, DeploymentCredentialVault vault, ILogger<ProvisioningQueueWorker> logger, PanelOperationGate gate, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessNextAsync(stoppingToken);
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Provisioning queue cycle failed.");
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }
    }

    private async Task ProcessNextAsync(CancellationToken cancellationToken)
    {
        using var operation = await gate.EnterAsync(cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var job = await db.ProvisioningJobs
            .FromSqlRaw("SELECT TOP (1) * FROM [ProvisioningJobs] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [Status] = N'Queued' ORDER BY [CreatedAt], [Id]")
            .Include(item => item.Project).ThenInclude(project => project.Components)
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        job.Status = ProvisioningJobStatus.Running;
        job.Stage = "Preparing project resources";
        job.StartedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        try
        {
            if (job.Project.MonitoringOnly) throw new InvalidOperationException("Existing sites are registered for monitoring only.");
            var credentials = await db.DeploymentCredentials.AsNoTracking()
                .Where(item => item.ProjectId == job.ProjectId && (item.Kind == "ftp.username" || item.Kind == "ftp.password"))
                .ToDictionaryAsync(item => item.Kind, cancellationToken);
            if (!credentials.TryGetValue("ftp.username", out var username) || !credentials.TryGetValue("ftp.password", out var password))
                throw new InvalidOperationException("Project FTP credentials are missing.");

            var project = job.Project;
            var domains = await db.ProjectDomains.AsNoTracking().Where(item => item.ProjectId == project.Id).ToListAsync(cancellationToken);
            var environmentCredential = await db.DeploymentCredentials.AsNoTracking()
                .FirstOrDefaultAsync(item => item.ProjectId == job.ProjectId && item.Kind == "app.environment", cancellationToken);
            var environmentVariables = environmentCredential is null
                ? new Dictionary<string, string>()
                : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(vault.Reveal(environmentCredential)) ?? new();
            var localOnly = configuration.GetValue<bool>("Deployment:LocalOnly");
            var request = new ProvisioningRequest(
                Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, ProvisioningOperation.ReconcileProject,
                project.Domain, project.ApiSubdomain, project.SslEnabled, project.RollbackRetention,
                vault.Reveal(username), vault.Reveal(password),
                ProvisioningComponentRequest.ForProject(project),
                environmentVariables,
                domains.Select(ProjectDomainRules.ToRequest).ToArray(), LocalOnly: localOnly);

            job.Stage = "Configuring FTP, Nginx, and services";
            await db.SaveChangesAsync(cancellationToken);
            var result = await helper.SubmitAsync(request, cancellationToken);
            if (result.Succeeded)
                await ProjectCertificates.UpdateAsync(db, project.Id, domains, result.Certificates ?? [], cancellationToken);
            job.Status = result.Succeeded ? ProvisioningJobStatus.Succeeded : ProvisioningJobStatus.Failed;
            job.Stage = result.Stage;
            job.FailureDetails = result.Succeeded ? null : result.SafeMessage ?? "Project provisioning failed.";
            job.FinishedAt = DateTimeOffset.UtcNow;
            db.AuditLogs.Add(new AuditLog
            {
                ActorUserId = null,
                Action = result.Succeeded ? "Project.Provisioned" : "Project.ProvisioningFailed",
                EntityType = "DeploymentProject",
                EntityId = project.Id.ToString(),
                SafeDetails = result.Succeeded ? "FTP account, deployment watcher, Nginx, and service configuration reconciled." : result.SafeMessage
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Project provisioning failed for job {JobId}.", job.Id);
            job.Status = ProvisioningJobStatus.Failed;
            job.Stage = "Provisioning failed";
            job.FailureDetails = "Provisioning failed. Check the helper service logs for a safe error code.";
            job.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

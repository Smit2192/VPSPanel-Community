using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class ProjectEnvironmentApplier(ApplicationDbContext db, DeploymentCredentialVault vault,
    IProvisioningHelperClient helper, IConfiguration configuration)
{
    // Caller holds the operation gate. Apply only after saving the encrypted values.
    public async Task<ProvisioningResult> Apply(DeploymentProject project, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var credentials = await db.DeploymentCredentials.AsNoTracking().Where(c => c.ProjectId == project.Id && (c.Kind == "ftp.username" || c.Kind == "ftp.password")).ToDictionaryAsync(c => c.Kind, ct);
        if (!credentials.TryGetValue("ftp.username", out var username) || !credentials.TryGetValue("ftp.password", out var password))
            return new(false, "Environment not applied", "credentials-missing", "Deployment credentials are missing. Values remain saved for the next deployment.");
        var localOnly = configuration.GetValue<bool>("Deployment:LocalOnly");
        var domains = await db.ProjectDomains.Where(domain => domain.ProjectId == project.Id).ToListAsync(ct);
        var job = new ProvisioningJob { ProjectId = project.Id, Status = ProvisioningJobStatus.Running, Stage = "Applying runtime environment", StartedAt = DateTimeOffset.UtcNow };
        db.ProvisioningJobs.Add(job);
        await db.SaveChangesAsync(ct);
        ProvisioningResult result;
        try
        {
            result = await helper.SubmitAsync(new ProvisioningRequest(Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, ProvisioningOperation.ReconcileProject,
                project.Domain, project.ApiSubdomain, project.SslEnabled, project.RollbackRetention, vault.Reveal(username), vault.Reveal(password),
                ProvisioningComponentRequest.ForProject(project), values,
                domains.Select(ProjectDomainRules.ToRequest).ToArray(), LocalOnly: localOnly), ct);
            if (result.Succeeded)
                await ProjectCertificates.UpdateAsync(db, project.Id, domains, result.Certificates ?? [], ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.Status = ProvisioningJobStatus.Failed;
            job.Stage = "Environment apply interrupted";
            job.FailureDetails = "The apply request was interrupted. Check runtime configuration and retry Save and apply.";
            job.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception)
        {
            result = new(false, "Environment apply failed", "helper-failed", "Saved values could not be applied. Check the panel service journal, then retry Save and apply.");
        }
        job.Status = result.Succeeded ? ProvisioningJobStatus.Succeeded : ProvisioningJobStatus.Failed;
        job.Stage = result.Stage;
        job.FailureDetails = result.Succeeded ? null : result.SafeMessage;
        job.FinishedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return result;
    }
}

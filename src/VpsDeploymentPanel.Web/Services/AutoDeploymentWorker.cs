using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;

namespace VpsDeploymentPanel.Web.Services;

public sealed class AutoDeploymentWorker(IServiceScopeFactory scopes, PanelOperationGate gate, ILogger<AutoDeploymentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Check(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Automatic deployment check failed."); }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    public async Task Check(CancellationToken ct)
    {
        using var listScope = scopes.CreateScope();
        var ids = await listScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().DeploymentCredentials.AsNoTracking()
            .Where(row => row.Kind == ProjectDeploymentSettings.AutoKind).Select(row => row.ProjectId).Distinct().ToListAsync(ct);
        foreach (var id in ids)
            await CheckProject(id, ct);
    }

    public async Task CheckProject(Guid id, CancellationToken ct)
    {
            using var operation = await gate.EnterAsync(ct);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = scope.ServiceProvider.GetRequiredService<ProjectDeploymentSettings>();
            AutoDeploySettings? current = null;
            try
            {
                current = await settings.Read<AutoDeploySettings>(id, ProjectDeploymentSettings.AutoKind, ct);
                if (current is null) return;
                var project = await db.Projects.Include(p => p.Domains).Include(p => p.Components).ThenInclude(c => c.NodePackages).SingleOrDefaultAsync(p => p.Id == id, ct);
                if (project is null || project.UsesComponentRepositories) return;
                if (project.RepositoryUrl != current.RepositoryUrl || project.Branch != current.Branch)
                    throw new GitHubException("Repository or branch changed. Disable and re-enable automatic deployment to approve the new source.");
                var pending = await db.DeploymentReleases.AnyAsync(r => r.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(r.Status), ct);
                if (pending) return; // Observe pushes arriving during a build on the next idle cycle.
                var token = await scope.ServiceProvider.GetRequiredService<GitHubTokenProvider>().Get(current.ActorUserId, ct);
                var head = await scope.ServiceProvider.GetRequiredService<GitHubClient>().BranchHead(project, token, ct);
                var attempted = await db.DeploymentReleases.AnyAsync(r => r.ProjectId == id && r.CommitSha == head, ct);
                var message = "No new commit on the selected branch.";
                if (ProjectDeploymentSettings.ShouldQueue(current, project, head, pending, attempted))
                {
                    var requests = scope.ServiceProvider.GetRequiredService<DeploymentRequests>();
                    await requests.Authorize(project, current.ActorUserId, ct);
                    await requests.Queue(project, current.ActorUserId, "Automatic deployment: selected branch changed.", ct);
                    message = "New branch commit queued for deployment.";
                }
                await settings.Write(id, ProjectDeploymentSettings.AutoKind, current with { LastObservedSha = head, CheckedAt = DateTimeOffset.UtcNow, Message = message }, ct);
                await db.SaveChangesAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logger.LogWarning("Automatic deployment check failed for project {ProjectId}: {Type}", id, ex.GetType().Name);
                if (current is not null)
                {
                    db.ChangeTracker.Clear();
                    await settings.Write(id, ProjectDeploymentSettings.AutoKind, current with { CheckedAt = DateTimeOffset.UtcNow,
                        Message = ex is GitHubException ? ex.Message : "Automatic deployment check failed. Check the panel service journal." }, ct);
                    await db.SaveChangesAsync(ct);
                }
            }
    }
}

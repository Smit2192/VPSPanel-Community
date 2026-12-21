using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

// Legacy release rows have no ServerBuild field and therefore continue on GitHub Actions.
public sealed record ArtifactDeploymentContext(string ActorUserId, string RepositoryUrl, string Branch, string ProjectKey, string Workflow,
    bool ServerBuild = false);

public sealed class ArtifactDeploymentWorker(IServiceScopeFactory scopes, PanelOperationGate gate, ILogger<ArtifactDeploymentWorker> logger) : BackgroundService
{
    public static readonly string[] PendingStatuses = ["DeployQueued", "Preparing", "Building", "Downloading", "Deploying"];
    public const string ContextStage = "GitHub.ArtifactRequest";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var ids = await db.DeploymentReleases.AsNoTracking().Where(release => PendingStatuses.Contains(release.Status)
                    && db.DeploymentHistory.Any(item => item.ReleaseId == release.Id && item.Stage == ContextStage))
                    .OrderBy(release => release.CreatedAt).Select(release => release.Id).Take(10).ToListAsync(stoppingToken);
                foreach (var id in ids)
                    await Process(id, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Artifact deployment queue cycle failed."); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task Process(Guid id, CancellationToken ct)
    {
        // Serialize with deletion, backup/restore and server setup mutations.
        using var operation = await gate.EnterAsync(ct);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var helper = scope.ServiceProvider.GetRequiredService<IProvisioningHelperClient>();
        var vault = scope.ServiceProvider.GetRequiredService<DeploymentCredentialVault>();
        var github = scope.ServiceProvider.GetRequiredService<GitHubClient>();
        var tokens = scope.ServiceProvider.GetRequiredService<GitHubTokenProvider>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var localOnly = configuration.GetValue<bool>("Deployment:LocalOnly");
        var release = await db.DeploymentReleases.Include(release => release.Project).ThenInclude(project => project.Components).ThenInclude(component => component.NodePackages)
            .SingleOrDefaultAsync(release => release.Id == id, ct);
        if (release is null || !PendingStatuses.Contains(release.Status)) return;
        var project = release.Project;
        string? artifactPath = null;
        string? sourceArchivePath = null;
        ProvisioningJob? setupJob = null;
        try
        {
            var contextRow = await db.DeploymentHistory.AsNoTracking().SingleAsync(item => item.ReleaseId == id && item.Stage == ContextStage, ct);
            var context = JsonSerializer.Deserialize<ArtifactDeploymentContext>(contextRow.SafeDetails!) ?? throw new GitHubException("Deployment request metadata is missing.");
            var serverBuild = context.ServerBuild;
            var admin = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == context.ActorUserId, ct);
            var isAdmin = await db.UserRoles.AnyAsync(link => link.UserId == context.ActorUserId && db.Roles.Any(role => role.Id == link.RoleId && role.Name == "Administrators"), ct);
            if (admin is null || !isAdmin || admin.LockoutEnd > DateTimeOffset.UtcNow) throw new GitHubException("The administrator who requested deployment no longer has access.");
            var component = project.Components.SingleOrDefault(item => item.Id == release.ComponentId);
            var source = DeploymentRequests.GitHubSource(project, component);
            if (project.Key != context.ProjectKey || source.RepositoryUrl != context.RepositoryUrl ||
                source.Branch != context.Branch || GitHubClient.WorkflowName(source) != context.Workflow)
                throw new GitHubException("Project settings changed after deployment was requested. Start a new deployment.");
            if (DateTimeOffset.UtcNow - release.CreatedAt > TimeSpan.FromMinutes(45)) throw new GitHubException("Deployment timed out after 45 minutes. Retry the current branch.");
            var settings = scope.ServiceProvider.GetRequiredService<ProjectDeploymentSettings>();
            var missing = await settings.MissingVariables(project.Id, ct);
            if (missing.Count > 0) throw new GitHubException("Missing required environment variables: " + string.Join(", ", missing));
            var token = await tokens.Get(context.ActorUserId, ct);
            var credentials = await db.DeploymentCredentials.AsNoTracking().Where(item => item.ProjectId == project.Id).ToListAsync(ct);
            string Credential(string kind) => vault.Reveal(credentials.SingleOrDefault(item => item.Kind == kind)
                ?? throw new GitHubException("Project deployment credentials are missing. Generate them before deployment."));
            var ftpUsername = Credential("ftp.username");
            if (release.Status is "DeployQueued" or "Preparing")
            {
                release.Status = "Preparing";
                db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Server.Setup", Outcome = "Running", SafeDetails = "Preparing project directories, runtime configuration and services." });
                await db.SaveChangesAsync(ct);
                var setup = new ProvisioningJob { ProjectId = project.Id, Status = ProvisioningJobStatus.Running, Stage = "Preparing server for artifact deployment", StartedAt = DateTimeOffset.UtcNow };
                setupJob = setup;
                db.ProvisioningJobs.Add(setup);
                await db.SaveChangesAsync(ct);
                var variables = credentials.SingleOrDefault(item => item.Kind == "app.environment");
                var environment = variables is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(vault.Reveal(variables)) ?? new();
                var domains = await db.ProjectDomains.Where(domain => domain.ProjectId == project.Id).ToListAsync(ct);
                var prepared = await helper.SubmitAsync(new ProvisioningRequest(Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, ProvisioningOperation.ReconcileProject,
                    project.Domain, project.ApiSubdomain, project.SslEnabled, project.RollbackRetention, ftpUsername, Credential("ftp.password"),
                    ProvisioningComponentRequest.ForProject(project), environment,
                    domains.Select(ProjectDomainRules.ToRequest).ToArray(), LocalOnly: localOnly), ct);
                if (prepared.Succeeded)
                    await ProjectCertificates.UpdateAsync(db, project.Id, domains, prepared.Certificates ?? [], ct);
                setup.Status = prepared.Succeeded ? ProvisioningJobStatus.Succeeded : ProvisioningJobStatus.Failed;
                setup.Stage = prepared.Stage;
                setup.FailureDetails = prepared.Succeeded ? null : prepared.SafeMessage;
                setup.FinishedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                if (!prepared.Succeeded) throw new GitHubException(prepared.SafeMessage ?? "Server setup failed.");
                db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Server.Setup", Outcome = "Succeeded", SafeDetails = prepared.Stage });
                foreach (var queued in await db.ProvisioningJobs.Where(job => job.ProjectId == project.Id && (job.Status == ProvisioningJobStatus.Queued
                    || job.Id != setup.Id && job.Status == ProvisioningJobStatus.Running && job.Stage == "Preparing server for artifact deployment")).ToListAsync(ct))
                {
                    queued.Status = ProvisioningJobStatus.Superseded;
                    queued.Stage = "Superseded by deployment setup";
                    queued.FinishedAt = DateTimeOffset.UtcNow;
                }
                if (serverBuild)
                {
                    release.CommitSha = await github.BranchHead(source, token, ct);
                    release.Status = "Building";
                    db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Server.Build", Outcome = "Requested", SafeDetails = "Pinned branch commit for the VPS build." });
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    // A crash during GitHub dispatch must not cause duplicate builds.
                    var buildArguments = await settings.ReadDockerBuildArguments(project, ct);
                    var yaml = scope.ServiceProvider.GetRequiredService<GitHubWorkflowGenerator>()
                        .GenerateArtifact(project, component, componentBuildArguments: buildArguments);
                    release.CommitSha = await github.InstallBuildWorkflow(source, yaml, token, ct);
                    release.Status = "Building";
                    db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "GitHub.Build", Outcome = "Requested", SafeDetails = "Build workflow installed; requesting the selected branch." });
                    await db.SaveChangesAsync(ct);
                    await github.DispatchBuild(source, release.ReleaseId, token, ct);
                    return;
                }
            }
            artifactPath = Path.Combine("/var/lib/vps-panel/artifacts", id.ToString("N") + ".zip");
            var maxArtifactMiB = await db.MonitoringConfigurations.AsNoTracking().Select(value => (int?)value.MaxArtifactMiB).FirstOrDefaultAsync(ct)
                ?? ArtifactSizeLimits.DefaultMiB;
            if (serverBuild)
            {
                sourceArchivePath = Path.Combine("/var/lib/vps-panel/artifacts", id.ToString("N") + ".source.zip");
                if (File.Exists(sourceArchivePath)) File.Delete(sourceArchivePath);
                await github.DownloadSourceArchive(source, release.CommitSha, sourceArchivePath, token, ct);
                db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Server.Source", Outcome = "Succeeded", SafeDetails = "Fetched the exact GitHub commit to the VPS." });
                await db.SaveChangesAsync(ct);
                var buildComponents = component is null ? project.Components : [component];
                var dockerArguments = await settings.ReadDockerBuildArguments(project, ct);
                var publicBuildVariables = await settings.ReadPublicBuildVariables(project.Id, ct);
                var buildRequest = new ServerBuildRequest(Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, id,
                    release.CommitSha, buildComponents.Select(item => new ServerBuildComponent(item.Technology.ToString(), item.SourceDirectory,
                        item.OutputDirectory, component is null && project.Components.Count > 1 ? item.DeploymentDestination : ".",
                        item.ProjectFile, item.PackageManager, item.PackageManagerVersion,
                        dockerArguments.GetValueOrDefault(item.Id), item.NodePackages.Select(package => package.Name + "@" + package.Version).ToArray())).ToArray(), maxArtifactMiB,
                    project.Strategy.ToString(), publicBuildVariables);
                var built = await helper.BuildServerArtifactAsync(buildRequest, ct);
                if (!built.Succeeded) throw new GitHubException(built.SafeMessage ?? "The VPS build failed.");
                db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Server.Build", Outcome = "Succeeded", SafeDetails = "The pinned commit was built on the VPS." });
            }
            else
            {
                var run = await github.FindBuild(source, release.ReleaseId, token, ct);
                if (run is null) return;
                if (run.Value.GetProperty("head_sha").GetString() != release.CommitSha)
                    throw new GitHubException("The GitHub build commit differs from the requested commit. Retry deployment.");
                if (run.Value.GetProperty("status").GetString() != "completed") return;
                if (run.Value.GetProperty("conclusion").GetString() != "success")
                    throw new GitHubException("The GitHub build failed or was cancelled. Open the repository's Actions page for its build logs.");
                release.Status = "Downloading";
                if (!await db.DeploymentHistory.AnyAsync(item => item.ReleaseId == id && item.Stage == "GitHub.Artifact", ct))
                    db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "GitHub.Artifact", Outcome = "Running", SafeDetails = "Build succeeded; downloading the artifact for the verified commit." });
                await db.SaveChangesAsync(ct);
                if (File.Exists(artifactPath)) File.Delete(artifactPath);
                await github.DownloadBuild(source, run.Value.GetProperty("id").GetInt64(), artifactPath, token, ct, maxArtifactMiB);
            }
            release.Status = "Deploying";
            db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Server.Activation", Outcome = "Running", SafeDetails = "Artifact downloaded; validating and activating the release." });
            await db.SaveChangesAsync(ct);
            var result = await helper.DeployArtifactAsync(new ProjectArtifactRequest(Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, project.Domain, ftpUsername, id, release.CommitSha, maxArtifactMiB, ComponentId: release.ComponentId), ct);
            if (!result.Succeeded) throw new GitHubException(result.SafeMessage ?? "The server could not activate the build.");
            foreach (var active in await db.DeploymentReleases.Where(item => item.ProjectId == project.Id && item.ComponentId == release.ComponentId && item.IsActive).ToListAsync(ct)) active.IsActive = false;
            release.Status = "Deployed";
            release.IsActive = true;
            release.ActivatedAt = DateTimeOffset.UtcNow;
            db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Artifact.Activated", Outcome = "Succeeded", SafeDetails = "Requested commit activated by the restricted deployment helper." });
            db.AuditLogs.Add(new AuditLog { ActorUserId = context.ActorUserId, Action = "Project.Deployed", EntityType = "DeploymentProject", EntityId = project.Id.ToString(), SafeDetails = "GitHub build artifact activated." });
            await db.SaveChangesAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Artifact deployment {ReleaseId} failed for project {ProjectId}.", id, project.Id);
            release.Status = "Failed";
            release.FailureDetails = ex is GitHubException or HelperInvocationException ? ex.Message : "Deployment failed. Check the panel service journal.";
            if (setupJob?.Status == ProvisioningJobStatus.Running)
            {
                setupJob.Status = ProvisioningJobStatus.Failed;
                setupJob.Stage = "Deployment setup failed";
                setupJob.FailureDetails = release.FailureDetails;
                setupJob.FinishedAt = DateTimeOffset.UtcNow;
            }
            db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = id, Stage = "Artifact.Deployment", Outcome = "Failed", SafeDetails = release.FailureDetails });
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            if (artifactPath is not null && File.Exists(artifactPath)) File.Delete(artifactPath);
            if (sourceArchivePath is not null && File.Exists(sourceArchivePath)) File.Delete(sourceArchivePath);
        }
    }
}

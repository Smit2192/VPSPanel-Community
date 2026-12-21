using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class DeploymentRequests(ApplicationDbContext db, GitHubTokenProvider tokens, GitHubClient github,
    ProjectDeploymentSettings settings, IConfiguration configuration)
{
    public static DeploymentProject GitHubSource(DeploymentProject project, DeploymentComponent? component)
    {
        if (project.UsesComponentRepositories != (component is not null) ||
            component is not null && !project.Components.Contains(component))
            throw new GitHubException("Select a deployment component for this project.");
        return component is null ? project : new DeploymentProject
        {
            Id = component.Id, Key = project.Key, Domain = project.Domain, Name = $"{project.Name} / {component.Name}",
            RepositoryUrl = component.RepositoryUrl!, Branch = component.Branch!
        };
    }

    public async Task<string> Authorize(DeploymentProject project, string actor, CancellationToken ct, DeploymentComponent? component = null)
    {
        var errors = new ProjectConfigurationValidator().Validate(project);
        if (errors.Count > 0) throw new GitHubException(string.Join(" ", errors));
        var missing = await settings.MissingVariables(project.Id, ct);
        if (missing.Count > 0) throw new GitHubException("Missing required environment variables: " + string.Join(", ", missing));
        return await AuthorizeRepositories([GitHubSource(project, component).RepositoryUrl], actor, ct);
    }

    public async Task<string> AdministratorToken(string actor, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("Deployment:Enabled")) throw new GitHubException("One-click deployment is disabled.");
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == actor, ct);
        if (user is null || user.LockoutEnd > DateTimeOffset.UtcNow || !await db.UserRoles.AnyAsync(link => link.UserId == actor
            && db.Roles.Any(role => role.Id == link.RoleId && role.Name == "Administrators"), ct))
            throw new GitHubException("The deployment administrator no longer has access.");
        return await tokens.Get(actor, ct);
    }

    public async Task<string> AuthorizeRepositories(IEnumerable<string> urls, string actor, CancellationToken ct)
    {
        var token = await AdministratorToken(actor, ct);
        var repositories = urls.Select(GitHubClient.RepositoryName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>(repositories, StringComparer.OrdinalIgnoreCase);
        var serverBuild = configuration.GetValue<bool>("Deployment:ServerBuild");
        foreach (var installation in (await github.Installations(token, ct)).Where(item => serverBuild ? item.CanRead : item.CanDeploy))
        {
            missing.ExceptWith((await github.Repositories(installation.Id, token, ct)).Select(repo => repo.FullName));
            if (missing.Count == 0) break;
        }
        if (missing.Count != 0) throw new GitHubException(serverBuild
            ? "Approve Contents read access for the selected repositories, then reconnect GitHub."
            : "Approve Contents, Workflows and Actions read/write access for the selected repositories, then reconnect GitHub.");
        foreach (var repository in repositories)
        {
            using var repo = await github.Get(GitHubClient.RepositoryPath(repository), token, ct);
            if (!serverBuild && (!repo.RootElement.TryGetProperty("permissions", out var permissions) || !permissions.TryGetProperty("push", out var push) || !push.GetBoolean()))
                throw new GitHubException($"Your connected GitHub account needs write access to {repository}.");
        }
        return token;
    }

    // Caller holds PanelOperationGate through SaveChanges to serialize admission.
    public async Task<DeploymentRelease?> Queue(DeploymentProject project, string actor, string trigger, CancellationToken ct, DeploymentComponent? component = null)
    {
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == project.Id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), ct)) return null;
        var source = GitHubSource(project, component);
        var release = new DeploymentRelease { ProjectId = project.Id, ComponentId = component?.Id, ReleaseId = "panel-" + Guid.NewGuid().ToString("N"), CommitSha = "pending", Status = "DeployQueued" };
        db.DeploymentReleases.Add(release);
        db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = release.Id, Stage = ArtifactDeploymentWorker.ContextStage,
            Outcome = "Requested", SafeDetails = JsonSerializer.Serialize(new ArtifactDeploymentContext(actor, source.RepositoryUrl, source.Branch, project.Key,
                GitHubClient.WorkflowName(source), configuration.GetValue<bool>("Deployment:ServerBuild"))) });
        db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = project.Id, ReleaseId = release.Id, Stage = "Deployment.Request", Outcome = "Queued", SafeDetails = trigger });
        db.AuditLogs.Add(new AuditLog { ActorUserId = actor, Action = "Project.DeploymentRequested", EntityType = "DeploymentProject", EntityId = project.Id.ToString(), SafeDetails = trigger });
        return release;
    }
}

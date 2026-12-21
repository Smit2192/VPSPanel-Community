using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

public sealed record DeploymentPlan(DeploymentProject Project, string Workflow, List<string> Blockers, bool LocalOnly,
    AutoDeploySettings? Automation = null, IReadOnlyDictionary<Guid, string>? ComponentWorkflows = null, bool ServerBuild = false);
public sealed record BuildLogView(DeploymentProject Project, DeploymentRelease Release, List<DeploymentHistory> Events,
    string? RunUrl, JsonElement? Jobs, long? SelectedJob, string Log, string? Error, bool ServerBuild = false);

[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken, EnableRateLimiting("github-api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeploymentController(ApplicationDbContext db, IConfiguration configuration, GitHubWorkflowGenerator generator,
    GitHubConnectionStore connections, GitHubTokenProvider tokens, GitHubClient github, ProjectDeploymentSettings settings,
    DeploymentRequests requests, DeploymentCredentialVault vault, IProvisioningHelperClient helper) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private async Task<DeploymentPlan> Plan(DeploymentProject project, CancellationToken ct)
    {
        var blockers = new List<string>();
        if (!configuration.GetValue<bool>("Deployment:Enabled")) blockers.Add("One-click deployment is disabled on this panel. Complete the server setup and enable Deployment__Enabled.");
        if (!OperatingSystem.IsLinux()) blockers.Add("Run the panel on your Linux VPS or WSL to deploy applications.");
        foreach (var path in new[] { "/usr/local/sbin/vps-panel-helper", "/usr/sbin/nginx", "/usr/sbin/vsftpd", "/usr/bin/rsync" })
            if (!System.IO.File.Exists(path)) blockers.Add("Missing server prerequisite: " + Path.GetFileName(path));
        if (!Directory.Exists("/var/lib/vps-panel/artifacts")) blockers.Add("The root-owned artifact staging directory has not been installed.");
        if (project.Components.Any(component => component.Technology == ComponentTechnology.Node) && !System.IO.File.Exists("/usr/bin/node")) blockers.Add("Install the Linux Node.js runtime for this server application.");
        if (project.Components.Any(component => component.Technology == ComponentTechnology.Docker) && !System.IO.File.Exists("/usr/bin/docker")) blockers.Add("Install Docker Engine before deploying Docker components.");
        if (!github.Options.Configured) blockers.Add("Configure the GitHub App connection on this panel.");
        try { if (await connections.Read(UserId, ct) is null) blockers.Add("Connect your GitHub account before deploying."); }
        catch (GitHubException ex) { blockers.Add(ex.Message); }
        var errors = new ProjectConfigurationValidator().Validate(project);
        blockers.AddRange(errors);
        var missing = await settings.MissingVariables(project.Id, ct);
        if (missing.Count > 0) blockers.Add("Missing required environment variables: " + string.Join(", ", missing));
        var localOnly = configuration.GetValue<bool>("Deployment:LocalOnly");
        var serverBuild = configuration.GetValue<bool>("Deployment:ServerBuild");
        if (serverBuild && !System.IO.File.Exists("/usr/bin/podman") && project.Components.Any(component => component.Technology is ComponentTechnology.Docker or ComponentTechnology.NextJs))
            blockers.Add("Install rootless Podman before building Docker or Next.js components on the VPS.");
        var buildArguments = await settings.ReadDockerBuildArguments(project, ct);
        if (project.UsesComponentRepositories)
            return new(project, "", blockers, localOnly, ComponentWorkflows: !serverBuild && errors.Count == 0
                ? project.Components.ToDictionary(component => component.Id,
                    component => generator.GenerateArtifact(project, component, componentBuildArguments: buildArguments))
                : null, ServerBuild: serverBuild);
        return new(project, !serverBuild && errors.Count == 0 ? generator.GenerateArtifact(project, componentBuildArguments: buildArguments) : "", blockers, localOnly,
            await settings.Read<AutoDeploySettings>(project.Id, ProjectDeploymentSettings.AutoKind, ct), ServerBuild: serverBuild);
    }

    [HttpGet("/Projects/{id:guid}/Deploy")]
    public async Task<IActionResult> Index(Guid id, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().Include(project => project.Domains)
            .Include(project => project.Components).ThenInclude(component => component.NodePackages).SingleOrDefaultAsync(project => project.Id == id, ct);
        return project is null ? NotFound() : View(await Plan(project, ct));
    }

    [HttpPost("/Projects/{id:guid}/Deploy")]
    public async Task<IActionResult> Start(Guid id, CancellationToken ct, Guid? componentId = null)
    {
        var project = await db.Projects.Include(project => project.Domains)
            .Include(project => project.Components).ThenInclude(component => component.NodePackages).SingleOrDefaultAsync(project => project.Id == id, ct);
        if (project is null) return NotFound();
        var component = project.Components.SingleOrDefault(item => item.Id == componentId);
        if (project.UsesComponentRepositories ? component is null : componentId is not null) return NotFound();
        var plan = await Plan(project, ct);
        if (plan.Blockers.Count > 0) { ModelState.AddModelError("", "Complete the setup requirements before deploying."); return View("Index", plan); }
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), ct))
        { TempData["Notice"] = "A deployment is already running for this project."; return RedirectToAction("Deployments", "Projects", new { id }); }
        try
        {
            await requests.Authorize(project, UserId, ct, component);
        }
        catch (GitHubException ex) { ModelState.AddModelError("", ex.Message); return View("Index", plan); }
        catch (HttpRequestException) { ModelState.AddModelError("", "GitHub could not be reached. No deployment was queued."); return View("Index", plan); }
        await requests.Queue(project, UserId, component is null ? "Manual deployment requested." : $"Manual deployment requested for {component.Name}.", ct, component);
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "Deployment requested. Follow server setup, build and activation progress below.";
        return RedirectToAction("Deployments", "Projects", new { id });
    }

    [HttpPost("/Projects/{id:guid}/Deploy/Retry/{releaseId:guid}")]
    public async Task<IActionResult> Retry(Guid id, Guid releaseId, CancellationToken ct)
    {
        var release = await db.DeploymentReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == releaseId && r.ProjectId == id && r.Status == "Failed", ct);
        if (release is null) return NotFound();
        // A retry is a new deployment of the current branch; it never reruns an old artifact silently.
        return await Start(id, ct, release.ComponentId);
    }

    [HttpPost("/Projects/{id:guid}/Deploy/Rollback/{releaseId:guid}")]
    public async Task<IActionResult> Rollback(Guid id, Guid releaseId, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().Include(item => item.Components).SingleOrDefaultAsync(item => item.Id == id, ct);
        if (project is null) return NotFound();
        var release = await db.DeploymentReleases.SingleOrDefaultAsync(item => item.Id == releaseId && item.ProjectId == id && item.Status == "Deployed" && !item.IsActive, ct);
        if (release is null) return NotFound();
        if (project.UsesComponentRepositories ? !project.Components.Any(component => component.Id == release.ComponentId) : release.ComponentId is not null)
            return NotFound();
        if (await db.DeploymentReleases.AnyAsync(item => item.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(item.Status), ct))
        { TempData["Error"] = "Wait for the current deployment to finish before rolling back."; return RedirectToAction("Deployments", "Projects", new { id }); }
        var ftpKey = new string((project.RuntimeKey ?? project.Key).Where(char.IsAsciiLetterOrDigit).Take(12).ToArray());
        var ftpUsername = $"ftp_{ftpKey}_{id.ToString("N")[..8]}";
        ProvisioningResult result;
        try { result = await helper.RollbackProjectAsync(new ProjectRollbackRequest(Guid.NewGuid(), id, project.RuntimeKey ?? project.Key, project.Domain, ftpUsername, release.CommitSha, ComponentId: release.ComponentId), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { TempData["Error"] = "Rollback could not reach the VPS helper. Check the panel service journal."; return RedirectToAction("Deployments", "Projects", new { id }); }
        if (!result.Succeeded) { TempData["Error"] = result.SafeMessage ?? "Rollback failed."; return RedirectToAction("Deployments", "Projects", new { id }); }
        foreach (var active in await db.DeploymentReleases.Where(item => item.ProjectId == id && item.ComponentId == release.ComponentId && item.IsActive).ToListAsync(ct)) active.IsActive = false;
        release.IsActive = true;
        release.ActivatedAt = DateTimeOffset.UtcNow;
        db.DeploymentHistory.Add(new DeploymentHistory { ProjectId = id, ReleaseId = release.Id, Stage = "Release.Rollback", Outcome = "Succeeded", SafeDetails = "Selected retained release activated." });
        db.AuditLogs.Add(new AuditLog { ActorUserId = UserId, Action = "Project.RolledBack", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = $"Activated retained release {release.CommitSha}." });
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "Prior release is active.";
        return RedirectToAction("Deployments", "Projects", new { id });
    }

    [HttpPost("/Projects/{id:guid}/Deploy/Automation")]
    public async Task<IActionResult> Automation(Guid id, bool enabled, CancellationToken ct)
    {
        var project = await db.Projects.Include(p => p.Domains).Include(p => p.Components).ThenInclude(c => c.NodePackages).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (project is null) return NotFound();
        if (project.UsesComponentRepositories) return RedirectToAction(nameof(Index), new { id });
        try
        {
            AutoDeploySettings? automation = null;
            if (enabled)
            {
                var plan = await Plan(project, ct);
                if (plan.Blockers.Count > 0) throw new GitHubException(string.Join(" ", plan.Blockers));
                var token = await requests.Authorize(project, UserId, ct);
                var head = await github.BranchHead(project, token, ct);
                automation = new(UserId, project.RepositoryUrl, project.Branch, head, DateTimeOffset.UtcNow, "Enabled. Waiting for the next branch commit.");
            }
            await settings.Write(id, ProjectDeploymentSettings.AutoKind, automation, ct);
            db.AuditLogs.Add(new AuditLog { ActorUserId = UserId, Action = enabled ? "Project.AutoDeployEnabled" : "Project.AutoDeployDisabled", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = "Automatic deployment setting changed." });
            await db.SaveChangesAsync(ct);
            TempData["Success"] = enabled ? "Automatic deployment enabled for future commits on the selected branch." : "Automatic deployment disabled. A deployment already queued will continue.";
        }
        catch (GitHubException ex) { TempData["Error"] = ex.Message; }
        catch (HttpRequestException) { TempData["Error"] = "GitHub could not be reached. The setting was not changed."; }
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpGet("/Projects/{id:guid}/Deploy/Logs/{releaseId:guid}")]
    public async Task<IActionResult> Logs(Guid id, Guid releaseId, long? jobId, CancellationToken ct)
    {
        var release = await db.DeploymentReleases.AsNoTracking().Include(r => r.Project).SingleOrDefaultAsync(r => r.ProjectId == id && r.Id == releaseId, ct);
        if (release is null) return NotFound();
        var events = await db.DeploymentHistory.AsNoTracking().Where(e => e.ReleaseId == releaseId && e.Stage != ArtifactDeploymentWorker.ContextStage).OrderBy(e => e.OccurredAt).Take(200).ToListAsync(ct);
        string? error = null, url = null;
        var log = "";
        JsonElement? jobs = null;
        long? selected = null;
        try
        {
            var contextRow = await db.DeploymentHistory.AsNoTracking().SingleOrDefaultAsync(e => e.ReleaseId == releaseId && e.Stage == ArtifactDeploymentWorker.ContextStage, ct);
            var context = contextRow is null ? null : JsonSerializer.Deserialize<ArtifactDeploymentContext>(contextRow.SafeDetails!);
            if (context is null) throw new GitHubException("No managed GitHub build was recorded for this release.");
            if (context.ServerBuild)
            {
                var path = Path.Combine("/var/log/vps-panel-builds", release.Id.ToString("N") + ".log");
                if (System.IO.File.Exists(path))
                {
                    try { log = await System.IO.File.ReadAllTextAsync(path, ct); }
                    catch (IOException) { error = "The VPS build log is temporarily unavailable."; }
                }
                else if (release.Status == "Failed") error = "The VPS build log is unavailable. Review the deployment events.";
                return View(new BuildLogView(release.Project, release, events, null, null, null, log, error, ServerBuild: true));
            }
            // Logs belong to the recorded repository/branch even if the project was later edited.
            var source = new DeploymentProject { Id = release.ComponentId ?? id, Name = release.Project.Name, Key = context.ProjectKey,
                Domain = release.Project.Domain, RepositoryUrl = context.RepositoryUrl, Branch = context.Branch };
            var token = await tokens.Get(UserId, ct);
            var run = await github.FindBuild(source, release.ReleaseId, token, ct);
            if (run is null) throw new GitHubException("The GitHub build has not appeared yet, or its logs have expired.");
            if (run.Value.GetProperty("head_sha").GetString() != release.CommitSha) throw new GitHubException("The GitHub run does not match this release's commit.");
            var runId = run.Value.GetProperty("id").GetInt64();
            url = "https://github.com/" + GitHubClient.RepositoryName(source.RepositoryUrl) + "/actions/runs/" + runId;
            jobs = await github.BuildJobs(source, runId, token, ct);
            var available = jobs.Value.EnumerateArray().ToArray();
            if (jobId is not null && !available.Any(j => j.GetProperty("id").GetInt64() == jobId)) return NotFound();
            selected = jobId ?? available.FirstOrDefault(j => j.TryGetProperty("conclusion", out var conclusion) && conclusion.GetString() == "failure").TryJobId()
                ?? available.FirstOrDefault().TryJobId();
            if (selected is not null) log = await github.JobLog(source, selected.Value, token, ct);
            var secrets = new List<string> { token, github.Options.ClientSecret };
            foreach (var credential in await db.DeploymentCredentials.AsNoTracking().Where(c => c.ProjectId == id && (c.Kind == "app.environment" || c.Kind == "ftp.password")).ToListAsync(ct))
            {
                var value = vault.Reveal(credential);
                if (credential.Kind == "app.environment") secrets.AddRange((JsonSerializer.Deserialize<Dictionary<string, string>>(value) ?? new()).Values);
                else secrets.Add(value);
            }
            log = DeploymentLogRedactor.Redact(log, secrets);
        }
        catch (GitHubException ex) { error = ex.Message; }
        catch (HttpRequestException) { error = "GitHub logs are temporarily unavailable. Try again shortly."; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { error = "GitHub logs took too long to load. Try again shortly."; log = ""; }
        catch (InvalidOperationException) { error = "Protected project configuration could not be read. Check the panel encryption configuration."; log = ""; }
        return View(new BuildLogView(release.Project, release, events, url, jobs, selected, log, error));
    }
}

internal static class BuildJobJson
{
    public static long? TryJobId(this JsonElement job) => job.ValueKind == JsonValueKind.Object && job.TryGetProperty("id", out var id) ? id.GetInt64() : null;
}

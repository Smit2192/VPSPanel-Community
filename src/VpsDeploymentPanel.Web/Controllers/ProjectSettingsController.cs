using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken]
public sealed class ProjectSettingsController(ApplicationDbContext db, DeploymentCredentialVault vault, IProvisioningHelperClient helper,
    ILogger<ProjectSettingsController> logger, IConfiguration configuration, ProjectDeploymentSettings deploymentSettings) : Controller
{
    [HttpGet("/Projects/{id:guid}/Settings")]
    public async Task<IActionResult> Index(Guid id, CancellationToken token)
    {
        var project = await db.Projects.AsNoTracking().Include(x => x.Components).Include(x => x.Domains).FirstOrDefaultAsync(x => x.Id == id, token);
        if (project is null) return NotFound();
        var username = await db.DeploymentCredentials.AsNoTracking().FirstOrDefaultAsync(x => x.ProjectId == id && x.Kind == "ftp.username", token);
        var certificates = await db.SslCertificates.AsNoTracking().Where(x => x.ProjectId == id).ToDictionaryAsync(x => x.ProjectDomainId, token);
        var deployment = await db.DeploymentConfigurations.AsNoTracking().FirstOrDefaultAsync(x => x.ProjectId == id, token);
        return View(new ProjectSettingsViewModel
        {
            Project = project, Domains = project.Domains.OrderByDescending(x => x.IsPrimary).ThenBy(x => x.HostName).ToArray(),
            Certificates = certificates, FtpUsername = username is null ? null : vault.Reveal(username), Deployment = deployment,
            DockerBuildArguments = await deploymentSettings.ReadDockerBuildArguments(project, token),
            PublicBuildVariables = await deploymentSettings.ReadPublicBuildVariables(project.Id, token)
        });
    }

    [HttpPost("/Projects/{id:guid}/Settings/PublicBuildVariables"), ConfigurationWrite]
    public async Task<IActionResult> SavePublicBuildVariables(Guid id, string? buildVariables, CancellationToken token)
    {
        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
        if (project is null || project.MonitoringOnly) return NotFound();
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), token))
            return Error(id, "Wait for the current deployment to finish before changing build variables.");
        try { await deploymentSettings.SetPublicBuildVariables(id, buildVariables, token); }
        catch (ArgumentException ex) { return Error(id, ex.Message); }
        Audit(id, "Project.PublicBuildVariablesChanged", "Updated public frontend build variables.");
        await db.SaveChangesAsync(token);
        TempData["Notice"] = "Public build variables saved for the next VPS build.";
        return RedirectToAction(nameof(Index), null, new { id }, "public-build-variables");
    }

    [HttpPost("/Projects/{id:guid}/Settings/DockerBuildArguments/{componentId:guid}"), ConfigurationWrite]
    public async Task<IActionResult> SaveDockerBuildArguments(Guid id, Guid componentId, string? buildArguments, CancellationToken token)
    {
        var project = await db.Projects.AsNoTracking().Include(item => item.Components).SingleOrDefaultAsync(item => item.Id == id, token);
        if (project is null || project.MonitoringOnly ||
            !project.Components.Any(component => component.Id == componentId && component.Technology == ComponentTechnology.Docker))
            return NotFound();
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), token))
            return Error(id, "Wait for the current deployment to finish before changing Docker build arguments.");

        try { await deploymentSettings.SetDockerBuildArguments(project, componentId, buildArguments, token); }
        catch (ArgumentException ex) { return Error(id, ex.Message); }
        Audit(id, "Project.DockerBuildArgumentsChanged", "Updated public Docker build arguments for a component.");
        await db.SaveChangesAsync(token);
        TempData["Notice"] = "Docker build arguments saved. They will be included in the next managed build or workflow download.";
        return RedirectToAction(nameof(Index), null, new { id }, "docker-build-arguments");
    }

    [HttpPost("/Projects/{id:guid}/Settings/Rename")]
    public async Task<IActionResult> Rename(Guid id, ProjectRenameInput input, CancellationToken token)
    {
        var project = await db.Projects.FirstOrDefaultAsync(x => x.Id == id, token);
        if (project is null) return NotFound();
        if (!ModelState.IsValid) return Error(id, "Enter a display name of up to 80 characters and a valid project key.");
        var name = input.Name.Trim();
        var key = input.Key.Trim().ToLowerInvariant();
        if (!ProjectConfigurationValidator.IsProjectKey(key) || name.Length == 0) return Error(id, "Enter a valid display name and lowercase project key.");
        if (await ProjectConfigurationValidator.IdentityConflicts(db.Projects.Where(x => x.Id != id), name, key).AnyAsync(token))
            return Error(id, "The display name or project key is already in use.");
        if (project.Key != key && !input.ConfirmKeyChange) return Error(id, "Confirm the project key change before saving.");
        if (project.Key != key && await db.ProvisioningJobs.AnyAsync(x => x.ProjectId == id && (x.Status == ProvisioningJobStatus.Queued || x.Status == ProvisioningJobStatus.Running), token)) return Error(id, "Wait for provisioning to finish before changing the project key.");
        if (project.Name == name && project.Key == key) return RedirectToAction(nameof(Index), new { id });
        var previousName = project.Name;
        var previousKey = project.Key;
        project.Rename(name, key);
        Audit(id, previousKey == key ? "Project.Renamed" : "Project.KeyChanged", $"Display name '{previousName}' became '{name}'. Project key '{previousKey}' became '{key}'.");
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException) { return Error(id, "The project name or key conflicts with another project."); }
        TempData["Notice"] = "Project identity updated.";
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost("/Projects/{id:guid}/Settings/Branch")]
    public async Task<IActionResult> SaveBranch(Guid id, string? branch, CancellationToken token)
    {
        var project = await db.Projects.FirstOrDefaultAsync(item => item.Id == id, token);
        if (project is null || project.MonitoringOnly) return NotFound();
        if (project.UsesComponentRepositories) return RedirectToAction(nameof(Index), null, new { id }, "component-repositories");

        var requestedBranch = branch?.Trim(' ') ?? string.Empty;
        if (!ModelState.IsValid || !ProjectConfigurationValidator.IsBranchName(requestedBranch))
            return Error(id, "Enter a valid Git branch name of up to 100 characters.");

        if (project.Branch == requestedBranch)
            return RedirectToAction(nameof(Index), null, new { id }, "deployment-branch");

        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), token))
            return Error(id, "Wait for the current deployment to finish before changing the branch.");

        var automation = await db.DeploymentCredentials.Where(row => row.ProjectId == id && row.Kind == ProjectDeploymentSettings.AutoKind).ToListAsync(token);
        var previousBranch = project.Branch;
        project.Branch = requestedBranch;
        db.DeploymentCredentials.RemoveRange(automation);
        var auditDetails = $"Deployment branch changed from '{previousBranch}' to '{requestedBranch}'.";
        if (automation.Count > 0) auditDetails += " Automatic deployment was disabled pending approval of the new branch.";
        Audit(id, "Project.BranchChanged", auditDetails);
        await db.SaveChangesAsync(token);

        TempData["Notice"] = automation.Count > 0
            ? "Deployment branch updated. Re-enable automatic deployment for the new branch."
            : "Deployment branch updated.";
        return RedirectToAction(nameof(Index), null, new { id }, "deployment-branch");
    }

    [HttpPost("/Projects/{id:guid}/Settings/FrontendHosting")]
    public async Task<IActionResult> SaveFrontendHosting(Guid id, bool hosted, CancellationToken token)
    {
        var project = await db.Projects.Include(item => item.Components).FirstOrDefaultAsync(item => item.Id == id, token);
        if (project is null || project.MonitoringOnly) return NotFound();
        if (project.UsesComponentRepositories) return RedirectToAction(nameof(Index), null, new { id }, "component-repositories");
        if (!ModelState.IsValid || !ProjectConfigurationValidator.SupportsHostedReact(project))
            return Error(id, "This setting requires an ASP.NET Core project with at most one React component.");

        var alreadyHosted = project.Strategy == DeploymentStrategy.AspNetCoreHostedReact;
        if (hosted == alreadyHosted) return RedirectToAction(nameof(Index), null, new { id }, "frontend-hosting");

        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), token) ||
            await db.ProvisioningJobs.AnyAsync(job => job.ProjectId == id && job.Status == ProvisioningJobStatus.Running, token))
            return Error(id, "Wait for deployment and provisioning to finish before changing frontend hosting.");

        project.Strategy = hosted ? DeploymentStrategy.AspNetCoreHostedReact : DeploymentStrategy.Together;
        Audit(id, "Project.FrontendHostingChanged", hosted ? "ASP.NET Core will serve the published React frontend." : "ASP.NET Core hosted React has been disabled.");
        await db.SaveChangesAsync(token);
        TempData["Notice"] = "Frontend hosting saved. The next managed deployment will regenerate the workflow and apply the server settings.";
        return RedirectToAction(nameof(Index), null, new { id }, "frontend-hosting");
    }

    [HttpPost("/Projects/{id:guid}/Settings/ComponentRepositories")]
    public async Task<IActionResult> SaveComponentRepositories(Guid id, List<ComponentRepositoryInput> sources, CancellationToken token)
    {
        var project = await db.Projects.Include(item => item.Components).SingleOrDefaultAsync(item => item.Id == id, token);
        if (project is null || project.MonitoringOnly || project.Components.Count != 2) return NotFound();
        if (project.Strategy == DeploymentStrategy.AspNetCoreHostedReact)
            return Error(id, "Disable ASP.NET Core frontend hosting to deploy these two components separately.");
        if (!ModelState.IsValid || sources.Count != 2 || sources.Select(source => source.Id).ToHashSet().Count != 2 ||
            !project.Components.All(component => sources.Any(source => source.Id == component.Id)))
            return Error(id, "Provide a repository, branch and source folder for both components.");
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), token))
            return Error(id, "Wait for the current deployment to finish before changing component repositories.");

        foreach (var component in project.Components)
        {
            var source = sources.Single(item => item.Id == component.Id);
            component.RepositoryUrl = source.RepositoryUrl.Trim();
            component.Branch = source.Branch.Trim();
            component.SourceDirectory = source.SourceDirectory.Trim();
            component.ProjectFile = string.IsNullOrWhiteSpace(source.ProjectFile) ? null : source.ProjectFile.Trim();
        }
        project.Strategy = DeploymentStrategy.ComponentRepositories;
        var errors = new ProjectConfigurationValidator().Validate(project);
        if (errors.Count > 0) return Error(id, string.Join(" ", errors));
        var automation = await db.DeploymentCredentials.Where(row => row.ProjectId == id && row.Kind == ProjectDeploymentSettings.AutoKind).ToListAsync(token);
        db.DeploymentCredentials.RemoveRange(automation);
        Audit(id, "Project.ComponentRepositoriesChanged", "Updated repository and branch settings for independent component deployments.");
        await db.SaveChangesAsync(token);
        TempData["Notice"] = "Component repositories saved. Go to Deploy to start a frontend or backend deployment.";
        return RedirectToAction(nameof(Index), null, new { id }, "component-repositories");
    }

    [HttpPost("/Projects/{id:guid}/Settings/Domains")]
    public async Task<IActionResult> SaveDomain(Guid id, ProjectDomainInput input, CancellationToken token)
    {
        var project = await db.Projects.Include(x => x.Components).Include(x => x.Domains).FirstOrDefaultAsync(x => x.Id == id, token);
        if (project is null) return NotFound();
        var host = ProjectDomainRules.Normalize(input.HostName);
        if (!ModelState.IsValid || host is null) return Error(id, "Enter a valid root domain, subdomain, or wildcard hostname.");
        if (host.StartsWith("*.", StringComparison.Ordinal) && (input.IsPrimary || !input.SslEnabled || project.MonitoringOnly))
            return Error(id, "A wildcard must be a secondary domain with SSL enabled on a managed project.");
        if (project.Domains.Count >= 20 && input.DomainId is null) return Error(id, "A project can have at most 20 domains.");
        if (await ProjectDomainRules.IsAssignedElsewhereAsync(db, id, [host], token)) return Error(id, "This domain overlaps a domain assigned to another project.");
        if (project.Domains.Any(x => x.HostName == host && x.Id != input.DomainId)) return Error(id, "This domain is already listed.");
        var previous = Copy(project.Domains);
        var domain = input.DomainId is Guid domainId ? project.Domains.FirstOrDefault(x => x.Id == domainId) : null;
        if (input.DomainId is not null && domain is null) return NotFound();
        if (project.MonitoringOnly && (input.RedirectToPrimary || input.RedirectHttpToHttps))
            return Error(id, "Configure redirects on the server hosting this monitored site.");
        var httpsRedirect = input.SslEnabled && input.RedirectHttpToHttps;
        var promotesDomain = input.IsPrimary && domain?.IsPrimary != true && project.Domains.Count > 0;
        var changesRouting = domain is null ? input.RedirectToPrimary :
            domain.HostName != host || domain.SslEnabled && !input.SslEnabled || domain.RedirectToPrimary != input.RedirectToPrimary ||
            domain.SslEnabled && domain.RedirectHttpToHttps != httpsRedirect;
        if ((promotesDomain || changesRouting) && !input.ConfirmRoutingChange)
            return Error(id, "Confirm the routing change before saving.");
        var oldHost = domain?.HostName;
        if (domain is null)
        {
            domain = new ProjectDomain { ProjectId = id, HostName = host };
            db.ProjectDomains.Add(domain);
            if (!project.Domains.Contains(domain)) project.Domains.Add(domain);
        }
        domain.HostName = host;
        domain.SslEnabled = input.SslEnabled;
        domain.RedirectToPrimary = input.RedirectToPrimary;
        domain.RedirectHttpToHttps = httpsRedirect;
        if (input.IsPrimary) foreach (var item in project.Domains) item.IsPrimary = item == domain;
        if (project.Domains.Count(x => x.IsPrimary) != 1 || project.Domains.Any(x => x.IsPrimary && x.RedirectToPrimary)) return Error(id, "Choose one primary domain and disable its redirect to the primary.");
        ResetHealth(domain);
        if (oldHost is not null && oldHost != host)
        {
            var oldCertificate = await db.SslCertificates.FirstOrDefaultAsync(x => x.ProjectDomainId == domain.Id, token);
            if (oldCertificate is not null)
            {
                oldCertificate.LastSafeError = null;
                oldCertificate.IssuedAt = null;
                oldCertificate.LastRenewalAttemptAt = null;
            }
        }
        return await ApplyDomains(project, previous, "Project.DomainSaved", token, domain, oldHost ?? host);
    }

    [HttpPost("/Projects/{id:guid}/Settings/Domains/{domainId:guid}/Remove")]
    public async Task<IActionResult> RemoveDomain(Guid id, Guid domainId, bool confirmed, CancellationToken token)
    {
        var project = await db.Projects.Include(x => x.Components).Include(x => x.Domains).FirstOrDefaultAsync(x => x.Id == id, token);
        if (project is null) return NotFound();
        var domain = project.Domains.FirstOrDefault(x => x.Id == domainId);
        if (domain is null) return NotFound();
        if (domain.IsPrimary) return Error(id, "Set another primary domain before removing this one.");
        if (!confirmed) return Error(id, "Confirm domain removal before continuing.");
        var previous = Copy(project.Domains);
        project.Domains.Remove(domain);
        db.ProjectDomains.Remove(domain);
        var certificate = await db.SslCertificates.FirstOrDefaultAsync(x => x.ProjectDomainId == domain.Id, token);
        if (certificate is not null) db.SslCertificates.Remove(certificate);
        return await ApplyDomains(project, previous, "Project.DomainRemoved", token, previousHost: domain.HostName);
    }

    [HttpPost("/Projects/{id:guid}/Settings/Domains/{domainId:guid}/Renew")]
    public async Task<IActionResult> RenewSsl(Guid id, Guid domainId, CancellationToken token, bool fromSslManager = false)
    {
        var project = await db.Projects.Include(x => x.Components).Include(x => x.Domains).FirstOrDefaultAsync(x => x.Id == id, token);
        if (project is null) return NotFound();
        var domain = project.Domains.FirstOrDefault(x => x.Id == domainId);
        if (domain is null) return NotFound();
        if (!domain.SslEnabled || project.MonitoringOnly) return Error(id, "SSL renewal requires a managed project domain with SSL enabled.", fromSslManager);
        if (configuration.GetValue<bool>("Deployment:LocalOnly")) return Error(id, "Certificate issuance is disabled in local-only mode.", fromSslManager);
        return await ApplyDomains(project, Copy(project.Domains), "Project.CertificateRenewed", token, domain, domain.HostName, renew: true, fromSslManager: fromSslManager);
    }

    [HttpPost("/Projects/{id:guid}/Settings/Domains/{domainId:guid}/Ssl")]
    public async Task<IActionResult> SaveSsl(Guid id, Guid domainId, bool sslEnabled, bool redirectHttpToHttps, bool confirmed, CancellationToken token)
    {
        const bool fromSslManager = true;
        var project = await db.Projects.Include(x => x.Components).Include(x => x.Domains).FirstOrDefaultAsync(x => x.Id == id, token);
        var domain = project?.Domains.FirstOrDefault(x => x.Id == domainId);
        if (project is null || domain is null || project.MonitoringOnly) return NotFound();
        if (!ModelState.IsValid) return Error(id, "Enter valid SSL settings.", fromSslManager);
        if (!sslEnabled && domain.HostName.StartsWith("*.", StringComparison.Ordinal))
            return Error(id, "Wildcard domains require SSL. Remove the wildcard in project settings to stop serving it.", fromSslManager);
        if (!sslEnabled && domain.SslEnabled && !confirmed)
            return Error(id, "Confirm before disabling HTTPS for this domain.", fromSslManager);
        var redirect = sslEnabled && redirectHttpToHttps;
        if (sslEnabled == domain.SslEnabled && redirect == domain.RedirectHttpToHttps)
            return DomainSettingsRedirect(id, fromSslManager);

        var previous = Copy(project.Domains);
        domain.SslEnabled = sslEnabled;
        domain.RedirectHttpToHttps = redirect;
        ResetHealth(domain);
        return await ApplyDomains(project, previous, "Project.SslSettingsChanged", token, domain, domain.HostName, fromSslManager: fromSslManager);
    }

    [HttpPost("/Projects/{id:guid}/Settings/Domains/{domainId:guid}/Check")]
    public async Task<IActionResult> CheckDomain(Guid id, Guid domainId, string? probeHost, CancellationToken token)
    {
        var project = await db.Projects.Include(x => x.Domains).Include(x => x.Components).FirstOrDefaultAsync(x => x.Id == id, token);
        var domain = project?.Domains.FirstOrDefault(x => x.Id == domainId);
        if (domain is null) return NotFound();
        var host = domain.HostName;
        if (host.StartsWith("*.", StringComparison.Ordinal))
        {
            var concrete = ProjectDomainRules.Normalize(probeHost);
            if (concrete is null || concrete.StartsWith("*.", StringComparison.Ordinal) || !ProjectDomainRules.MatchesWildcard(host, concrete) ||
                project!.Domains.Any(item => item.HostName == concrete))
                return Error(id, "Enter a concrete hostname covered by this wildcard with no separate domain entry.");
            host = concrete;
        }
        if (project!.Domains.All(item => !item.IsPrimary)) return Error(id, "Select a primary domain first.");
        await VerifyDomainAsync(project, domain, host, token, report: true);
        return RedirectToAction(nameof(Index), new { id });
    }

    private async Task<IActionResult> ApplyDomains(DeploymentProject project, IReadOnlyList<ProjectDomainRequest> previous,
        string action, CancellationToken token, ProjectDomain? changed = null, string? previousHost = null, bool renew = false, bool fromSslManager = false)
    {
        var primary = project.Domains.SingleOrDefault(x => x.IsPrimary);
        if (primary is null) return Error(project.Id, "Select a primary domain first.", fromSslManager);
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == project.Id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), token))
            return Error(project.Id, "Wait for the current deployment to finish before changing domains or SSL.", fromSslManager);
        var oldPrimary = project.Domain;
        var oldApi = project.ApiSubdomain;
        var runtimeKey = project.RuntimeKey ?? project.Key;
        var components = ProvisioningComponentRequest.ForProject(project);
        var localOnly = configuration.GetValue<bool>("Deployment:LocalOnly");
        ProvisioningResult? applied = null;
        if (!project.MonitoringOnly)
        {
            var request = new ProjectDomainsRequest(project.Id, runtimeKey, Copy(project.Domains), components,
                RenewHost: renew ? changed?.HostName : null, ReconcileOnly: changed is null || !changed.SslEnabled, IssueHost: changed?.HostName,
                LocalOnly: localOnly);
            token.ThrowIfCancellationRequested();
            try { applied = await helper.ConfigureDomainsAsync(request, CancellationToken.None); }
            catch (Exception ex)
            {
                logger.LogError(ex, "Domain configuration helper failed for project {ProjectId}.", project.Id);
                await RestoreDomainsAsync(request with { Domains = previous });
                return Error(project.Id, "The VPS helper could not complete the Nginx update. Check the service journal.", fromSslManager);
            }
            if (!applied.Succeeded)
            {
                if (renew && changed is not null)
                {
                    var certificate = await db.SslCertificates.FirstOrDefaultAsync(x => x.ProjectDomainId == changed.Id, CancellationToken.None);
                    if (certificate is null)
                    {
                        certificate = new SslCertificateRecord { ProjectId = project.Id, ProjectDomainId = changed.Id, Status = "Pending SSL" };
                        db.SslCertificates.Add(certificate);
                    }
                    certificate.LastRenewalAttemptAt = DateTimeOffset.UtcNow;
                    certificate.LastSafeError = applied.SafeMessage;
                    Audit(project.Id, "Project.CertificateFailed", $"Certificate request for '{changed.HostName}' failed. {applied.SafeMessage}");
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                return Error(project.Id, applied.SafeMessage ?? "Nginx rejected the domain change.", fromSslManager);
            }
        }
        project.Domain = primary.HostName;
        project.SslEnabled = primary.SslEnabled;
        if (oldApi is not null && !project.Domains.Any(x => x.HostName == oldApi))
            project.ApiSubdomain = previousHost == oldApi && changed?.IsPrimary == false ? changed.HostName : null;
        if (oldApi == project.Domain) project.ApiSubdomain = null;
        if (oldPrimary != primary.HostName)
            foreach (var secondary in project.Domains.Where(x => x.RedirectToPrimary)) ResetHealth(secondary);
        foreach (var component in project.Components)
        {
            if (!Uri.TryCreate(component.HealthCheckUrl, UriKind.Absolute, out var health)) continue;
            var original = project.Domains.FirstOrDefault(x => x.HostName == health.IdnHost);
            if (original?.RedirectToPrimary == true || (original is null && previous.Any(x => x.HostName == health.IdnHost)))
                component.HealthCheckUrl = new UriBuilder(health)
                {
                    Host = changed is { RedirectToPrimary: false } && previousHost == health.IdnHost &&
                        !changed.HostName.StartsWith("*.", StringComparison.Ordinal) ? changed.HostName : primary.HostName
                }.Uri.AbsoluteUri;
        }
        try
        {
            await ProjectCertificates.UpdateAsync(db, project.Id, project.Domains, applied?.Certificates ?? [], CancellationToken.None, renew ? changed?.HostName : null);
            Audit(project.Id, action, $"Domain '{previousHost}' to '{changed?.HostName}'. Primary '{oldPrimary}' to '{primary.HostName}'. SSL requested: {changed?.SslEnabled}. Redirect to primary: {changed?.RedirectToPrimary}. Redirect HTTP to HTTPS: {changed?.RedirectHttpToHttps}.");
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not save domain configuration for project {ProjectId}.", project.Id);
            if (applied is null || await RestoreDomainsAsync(new ProjectDomainsRequest(project.Id, runtimeKey, previous, components, LocalOnly: localOnly)))
                return Error(project.Id, "The domain change could not be saved. The previous configuration was restored.", fromSslManager);
            return Error(project.Id, "The domain change could not be saved or restored on the VPS. Check the service journal.", fromSslManager);
        }
        if (changed is not null && !changed.HostName.StartsWith("*.", StringComparison.Ordinal) && !token.IsCancellationRequested)
        {
            try { await VerifyDomainAsync(project, changed, changed.HostName, token, report: false); }
            catch (DbUpdateException ex)
            {
                logger.LogWarning(ex, "Could not save domain health for project {ProjectId}.", project.Id);
                return Error(project.Id, "The domain change was saved. The verification result could not be saved.", fromSslManager);
            }
        }
        TempData["Notice"] = applied?.SafeMessage ?? "Domain settings saved.";
        return DomainSettingsRedirect(project.Id, fromSslManager);
    }

    private async Task VerifyDomainAsync(DeploymentProject project, ProjectDomain domain, string host, CancellationToken token, bool report)
    {
        var primary = project.Domains.Single(x => x.IsPrimary);
        var certificates = await db.SslCertificates.Where(x => x.ProjectId == project.Id &&
            (x.ProjectDomainId == primary.Id || x.ProjectDomainId == domain.Id) &&
            (x.Status == "Active" || x.Status == "Expired")).Select(x => x.ProjectDomainId).ToListAsync(token);
        var healthUrl = project.Components.Select(x => x.HealthCheckUrl)
            .Select(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null)
            .FirstOrDefault(uri => uri?.IdnHost == host);
        var message = await ProjectDomainVerification.CheckAsync(domain, primary,
            domain.SslEnabled && (project.MonitoringOnly || certificates.Contains(domain.Id)),
            certificates.Contains(primary.Id), report, host, healthUrl, token);
        await db.SaveChangesAsync(token);
        if (report) TempData[domain.HealthStatus is "Healthy" or "HTTP healthy" ? "Notice" : "Error"] = message;
    }

    private async Task<bool> RestoreDomainsAsync(ProjectDomainsRequest previous)
    {
        try
        {
            var result = await helper.ConfigureDomainsAsync(previous with { RenewHost = null, IssueHost = null, ReconcileOnly = true }, CancellationToken.None);
            if (result.Succeeded) return true;
            logger.LogError("Domain rollback failed for project {ProjectId} with error {ErrorCode}.", previous.ProjectId, result.ErrorCode);
        }
        catch (Exception ex) { logger.LogError(ex, "Domain rollback failed for project {ProjectId}.", previous.ProjectId); }
        return false;
    }

    private void Audit(Guid id, string action, string details) => db.AuditLogs.Add(new AuditLog
    {
        ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = action,
        EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = details
    });

    private static void ResetHealth(ProjectDomain domain)
    {
        domain.HealthStatus = "Unchecked";
        domain.DnsVerifiedAt = null;
        domain.LastHealthCheckAt = null;
        domain.LastHttpStatusCode = null;
    }

    private static IReadOnlyList<ProjectDomainRequest> Copy(IEnumerable<ProjectDomain> domains) => domains.Select(ProjectDomainRules.ToRequest).ToArray();
    private IActionResult Error(Guid id, string message, bool fromSslManager = false)
    {
        TempData["Error"] = message;
        return DomainSettingsRedirect(id, fromSslManager);
    }

    private IActionResult DomainSettingsRedirect(Guid id, bool fromSslManager) => fromSslManager
        ? RedirectToAction(nameof(SslManagerController.Index), "SslManager")
        : RedirectToAction(nameof(Index), new { id });
}

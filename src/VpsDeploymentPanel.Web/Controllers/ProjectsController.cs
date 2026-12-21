using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
using VpsDeploymentPanel.Web.ViewModels;
using System.Text;
using System.Text.Json;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize(Roles = "Administrators")]
public sealed class ProjectsController(ApplicationDbContext db, ProjectConfigurationValidator validator, GitHubWorkflowGenerator workflowGenerator, DeploymentCredentialVault credentialVault, IProvisioningHelperClient helper, IConfiguration configuration, ILogger<ProjectsController> logger,
    ProjectDeploymentSettings deploymentSettings, ProjectEnvironmentApplier environmentApplier, ProjectOverviewService overviewService,
    ProjectDatabaseProvisioning databaseProvisioning) : Controller
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [HttpGet("/Projects/ExportConfiguration")]
    public async Task<IActionResult> ExportConfiguration(CancellationToken cancellationToken)
    {
        var projects = await db.Projects.Where(x => x.RepositoryUrl != "").Include(x => x.Components).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var snapshot = await CreateSnapshot(projects, "AllProjects", cancellationToken);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = "Configuration.Exported", EntityType = "ConfigurationSnapshot", SafeDetails = $"Exported configuration for {projects.Count} projects." });
        await db.SaveChangesAsync(cancellationToken);
        return File(JsonSerializer.SerializeToUtf8Bytes(snapshot, SnapshotJsonOptions), "application/json", $"panel-configuration-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json");
    }

    [HttpGet("/Projects/{id:guid}/ExportConfiguration")]
    public async Task<IActionResult> ExportProjectConfiguration(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(x => x.Domains).Include(x => x.Components).ThenInclude(x => x.NodePackages).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        var snapshot = await CreateSnapshot([project], "Project", cancellationToken);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = "Configuration.Exported", EntityType = "DeploymentProject", EntityId = project.Id.ToString(), SafeDetails = "Exported project configuration snapshot." });
        await db.SaveChangesAsync(cancellationToken);
        return File(JsonSerializer.SerializeToUtf8Bytes(snapshot, SnapshotJsonOptions), "application/json", $"{project.Key}-configuration.json");
    }

    private async Task<ConfigurationSnapshot> CreateSnapshot(IReadOnlyList<DeploymentProject> projects, string exportType, CancellationToken cancellationToken)
    {
        var projectIds = projects.Select(x => x.Id).ToArray();
        var configurations = await db.DeploymentConfigurations.Where(x => projectIds.Contains(x.ProjectId)).ToDictionaryAsync(x => x.ProjectId, cancellationToken);
        var domains = await db.ProjectDomains.Where(x => projectIds.Contains(x.ProjectId)).OrderBy(x => x.HostName).ToListAsync(cancellationToken);
        var snapshots = projects.Select(project =>
        {
            configurations.TryGetValue(project.Id, out var config);
            return new ProjectConfigurationSnapshot(project.Id, project.Name, project.Key, project.Description, project.Domain, project.ApiSubdomain, SanitizeUrl(project.RepositoryUrl) ?? string.Empty, project.Branch, project.Environment, project.SslEnabled, project.Strategy.ToString(), project.RollbackRetention,
                project.Components.OrderBy(x => x.Name).Select(component => new ComponentConfigurationSnapshot(component.Name, component.Technology.ToString(), component.SourceDirectory, component.ProjectFile, component.PackageManager, component.PackageManagerVersion, component.BuildCommand, component.TestCommand, component.OutputDirectory, component.DeploymentDestination, component.Route, SanitizeUrl(component.HealthCheckUrl), component.ServiceName, component.Port, component.SpaFallback, SanitizeUrl(component.RepositoryUrl), component.Branch)).ToArray(),
                config is null ? null : new DeploymentSettingsSnapshot(config.FtpsHost, config.FtpsPort, config.RemoteDirectory, config.HealthCheckTimeoutSeconds, config.HealthCheckRetries, config.MigrationStrategy),
                domains.Where(x => x.ProjectId == project.Id).Select(x => new ProjectDomainSnapshot(x.HostName, x.IsPrimary, x.SslEnabled, x.RedirectToPrimary, x.RedirectHttpToHttps)).ToArray());
        }).ToArray();
        return new ConfigurationSnapshot(1, DateTimeOffset.UtcNow, exportType, snapshots);
    }
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(await db.Projects.Where(x => x.RepositoryUrl != "").Include(x => x.Components).OrderBy(x => x.Name).ToListAsync(cancellationToken));

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        var input = new ProjectWizardInput { Components = [new() { Name = "Application", Technology = ComponentTechnology.AspNetCore, SourceDirectory = ".", OutputDirectory = "publish", DeploymentDestination = "app", Route = "/" }, new()] };
        await PrepareCreate(input, cancellationToken);
        var port = ((int[])ViewBag.SuggestedPorts).FirstOrDefault();
        input.Components[0].Port = port > 0 ? port : null;
        return View(input);
    }

    private async Task PrepareCreate(ProjectWizardInput input, CancellationToken cancellationToken)
    {
        while (input.Components.Count < 2) input.Components.Add(new());
        var administratorIds = db.UserRoles.Where(link => db.Roles.Any(role => role.Id == link.RoleId && role.Name == "Administrators")).Select(link => link.UserId);
        input.AvailableUsers = await db.Users.AsNoTracking().Where(user => !administratorIds.Contains(user.Id))
            .OrderBy(user => user.Email).Select(user => new ProjectUserOption(user.Id, user.Email ?? user.UserName ?? user.Id)).ToListAsync(cancellationToken);
        ViewBag.SuggestedPorts = ProjectSetupDefaults.SuggestPorts(await db.Components.Where(component => component.Port.HasValue).Select(component => component.Port!.Value).ToListAsync(cancellationToken));
        ViewBag.ProvisioningEnabled = configuration.GetValue<bool>("Provisioning:Enabled");
    }

    private async Task<IActionResult> CreateErrors(ProjectWizardInput input, CancellationToken cancellationToken)
    {
        input.EnvironmentVariables = "";
        // Never send submitted secrets back to the browser, while preserving validation messages.
        ModelState.SetModelValue(nameof(input.EnvironmentVariables), "", "");
        input.DatabaseAdminPassword = null;
        ModelState.SetModelValue(nameof(input.DatabaseAdminPassword), "", "");
        await PrepareCreate(input, cancellationToken);
        return View("Create", input);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ProjectWizardInput input, CancellationToken cancellationToken)
    {
        input.Components ??= [];
        var componentCount = Math.Clamp(input.ComponentCount, 1, 2);
        for (var i = componentCount; i < 2; i++)
        {
            var prefix = $"Components[{i}]";
            foreach (var key in ModelState.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
                ModelState.Remove(key);
        }
        input.Components = input.Components.Take(componentCount).ToList();
        if (input.SeparateRepositories)
        {
            ModelState.Remove(nameof(input.RepositoryUrl));
            ModelState.Remove(nameof(input.Branch));
            if (input.Components.Count != 2 || input.SetupTemplate == "dotnet-react")
                ModelState.AddModelError(nameof(input.SeparateRepositories), "Choose two separately hosted components.");
            for (var i = 0; i < input.Components.Count; i++)
            {
                if (!ProjectConfigurationValidator.IsRepositoryUrl(input.Components[i].RepositoryUrl?.Trim()))
                    ModelState.AddModelError($"Components[{i}].RepositoryUrl", "Enter an HTTPS GitHub repository URL.");
                if (!ProjectConfigurationValidator.IsBranchName(input.Components[i].Branch?.Trim() ?? ""))
                    ModelState.AddModelError($"Components[{i}].Branch", "Enter a valid Git branch.");
            }
        }
        else if (input.Strategy == DeploymentStrategy.ComponentRepositories)
            ModelState.AddModelError(nameof(input.SeparateRepositories), "Select separate repositories and enter each repository and branch.");
        input.AssignedUserIds = (input.AssignedUserIds ?? []).Distinct().ToList();
        if (input.AssignedUserIds.Count > 500 || await db.Users.CountAsync(user => input.AssignedUserIds.Contains(user.Id), cancellationToken) != input.AssignedUserIds.Count)
            ModelState.AddModelError(nameof(input.AssignedUserIds), "Select existing users only (up to 500).");
        var parsedEnvironment = ParseEnvironmentVariables(input.EnvironmentVariables, out var environmentError);
        if (environmentError is not null) ModelState.AddModelError(nameof(input.EnvironmentVariables), environmentError);
        var newDatabase = input.DatabaseChoice == "New";
        var databaseName = string.IsNullOrWhiteSpace(input.DatabaseName) ? null : input.DatabaseName.Trim();
        var databasePassword = newDatabase && input.DatabaseEngine == "MSSQL" && !string.IsNullOrWhiteSpace(input.DatabaseAdminPassword)
            ? input.DatabaseAdminPassword
            : null;
        if (newDatabase)
        {
            if (!ProjectDatabaseProvisioning.Supports(input.DatabaseEngine))
                ModelState.AddModelError(nameof(input.DatabaseEngine), "Choose a database engine.");
            if (databaseName is not null && !ProjectDatabaseProvisioning.ValidDatabaseName(databaseName))
                ModelState.AddModelError(nameof(input.DatabaseName), "Use 3–60 letters, numbers or underscores, starting with a letter. Choose a non-system database name.");
            if (databasePassword is { Length: > 1024 })
                ModelState.AddModelError(nameof(input.DatabaseAdminPassword), "Use at most 1024 characters for the SQL Server administrator password.");
        }
        if (!ModelState.IsValid) return await CreateErrors(input, cancellationToken);
        var project = new DeploymentProject
        {
            Name = input.Name.Trim(), NameNormalized = input.Name.Trim().ToUpperInvariant(), Key = input.Key.Trim().ToLowerInvariant(), RuntimeKey = input.Key.Trim().ToLowerInvariant(), Description = input.Description?.Trim(),
            Domain = ProjectDomainRules.Normalize(input.Domain) ?? input.Domain.Trim().ToLowerInvariant(),
            ApiSubdomain = string.IsNullOrWhiteSpace(input.ApiSubdomain) ? null : ProjectDomainRules.Normalize(input.ApiSubdomain) ?? input.ApiSubdomain.Trim().ToLowerInvariant(),
            RepositoryUrl = (input.SeparateRepositories ? input.Components[0].RepositoryUrl! : input.RepositoryUrl).Trim(),
            Branch = (input.SeparateRepositories ? input.Components[0].Branch! : input.Branch).Trim(),
            Environment = input.Environment.Trim(),
            SslEnabled = input.SslEnabled,
            Strategy = input.SeparateRepositories ? DeploymentStrategy.ComponentRepositories
                : input.SetupTemplate == "dotnet-react" ? DeploymentStrategy.AspNetCoreHostedReact : input.Strategy,
            RollbackRetention = input.RollbackRetention,
            Components = input.Components.Select(x => new DeploymentComponent
            {
                Name = x.Name.Trim(), Technology = x.Technology, SourceDirectory = NormalizePath(x.SourceDirectory),
                RepositoryUrl = input.SeparateRepositories ? x.RepositoryUrl?.Trim() : null,
                Branch = input.SeparateRepositories ? x.Branch?.Trim() : null,
                ProjectFile = string.IsNullOrWhiteSpace(x.ProjectFile) ? null : NormalizePath(x.ProjectFile),
                PackageManager = x.PackageManager?.Trim(), PackageManagerVersion = x.PackageManagerVersion?.Trim(),
                OutputDirectory = x.Technology == ComponentTechnology.NextJs ? ".next" : NormalizePath(x.OutputDirectory),
                DeploymentDestination = NormalizePath(x.DeploymentDestination),
                Route = x.Route?.Trim(), HealthCheckUrl = x.HealthCheckUrl?.Trim(), ServiceName = x.ServiceName?.Trim(), Port = x.Port, SpaFallback = x.SpaFallback
            }).ToList()
        };
        foreach (var error in validator.Validate(project)) ModelState.AddModelError(string.Empty, error);
        if (await ProjectConfigurationValidator.IdentityConflicts(db.Projects, project.Name, project.Key).AnyAsync(cancellationToken))
            ModelState.AddModelError(string.Empty, "The project name or key conflicts with an existing project.");
        if (await ProjectDomainRules.IsAssignedElsewhereAsync(db, null, new[] { project.Domain, project.ApiSubdomain }.OfType<string>(), cancellationToken))
            ModelState.AddModelError(string.Empty, "A selected domain is assigned to another project.");
        var requestedPorts = project.Components.Where(x => x.Port != null).Select(x => x.Port!.Value).ToArray();
        if (requestedPorts.Length > 0 && await db.Components.AnyAsync(x => x.Port.HasValue && requestedPorts.Contains(x.Port.Value), cancellationToken))
            ModelState.AddModelError(string.Empty, "A selected port is already assigned to another project.");
        if (!ModelState.IsValid) return await CreateErrors(input, cancellationToken);
        if (newDatabase && await databaseProvisioning.CheckAvailable(input.DatabaseEngine!, databaseName, databasePassword, cancellationToken) is { } databaseError)
        {
            ModelState.AddModelError(nameof(input.DatabaseEngine), databaseError);
            return await CreateErrors(input, cancellationToken);
        }

        var ftpUsername = CreateFtpUsername(project);
        var ftpPassword = CreateFtpPassword();
        DeploymentCredential usernameCredential;
        DeploymentCredential passwordCredential;
        try
        {
            usernameCredential = credentialVault.Protect(project.Id, "ftp.username", ftpUsername);
            passwordCredential = credentialVault.Protect(project.Id, "ftp.password", ftpPassword);
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return await CreateErrors(input, cancellationToken);
        }

        var job = new ProvisioningJob { Project = project };
        db.DeploymentCredentials.AddRange(usernameCredential, passwordCredential);
        if (parsedEnvironment.Count > 0)
        {
            try { db.DeploymentCredentials.Add(credentialVault.Protect(project.Id, "app.environment", JsonSerializer.Serialize(parsedEnvironment))); }
            catch (InvalidOperationException ex) { ModelState.AddModelError(string.Empty, ex.Message); return await CreateErrors(input, cancellationToken); }
        }
        db.ProjectDomains.Add(new ProjectDomain { Project = project, HostName = project.Domain, IsPrimary = true, SslEnabled = project.SslEnabled, RedirectHttpToHttps = project.SslEnabled });
        if (project.ApiSubdomain is not null) db.ProjectDomains.Add(new ProjectDomain { Project = project, HostName = project.ApiSubdomain, SslEnabled = project.SslEnabled, RedirectHttpToHttps = project.SslEnabled });
        db.Projects.Add(project);
        foreach (var userId in input.AssignedUserIds)
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = userId, ClaimType = ProjectAccess.ClaimType, ClaimValue = project.Id.ToString() });
        db.ProvisioningJobs.Add(job);
        db.AuditLogs.Add(new AuditLog
        {
            ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            Action = "Project.Created", EntityType = "DeploymentProject", EntityId = project.Id.ToString(),
            SafeDetails = $"Queued provisioning job {job.Id}. Shared with {input.AssignedUserIds.Count} users."
        });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = $"Project created. Provisioning job {job.Id} is queued.";
        if (newDatabase)
        {
            var database = await databaseProvisioning.Create(project, input.DatabaseEngine!, databaseName, databasePassword,
                User.FindFirstValue(ClaimTypes.NameIdentifier), CancellationToken.None);
            TempData[database.Succeeded ? "Success" : "Error"] = database.Message;
        }
        return RedirectToAction(nameof(Details), new { id = project.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Access(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(project => project.Id == id, cancellationToken);
        if (project is null) return NotFound();
        var input = new ProjectSharingInput { ProjectId = id, ProjectName = project.Name,
            AssignedUserIds = await db.UserClaims.Where(claim => claim.ClaimType == ProjectAccess.ClaimType && claim.ClaimValue == id.ToString()).Select(claim => claim.UserId).ToListAsync(cancellationToken) };
        var wizard = new ProjectWizardInput();
        await PrepareCreate(wizard, cancellationToken);
        input.AvailableUsers = wizard.AvailableUsers;
        return View(input);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Access(Guid id, ProjectSharingInput input, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(project => project.Id == id, cancellationToken);
        if (project is null) return NotFound();
        input.AssignedUserIds = (input.AssignedUserIds ?? []).Distinct().ToList();
        if (input.AssignedUserIds.Count > 500 || await db.Users.CountAsync(user => input.AssignedUserIds.Contains(user.Id), cancellationToken) != input.AssignedUserIds.Count)
            ModelState.AddModelError(nameof(input.AssignedUserIds), "Select existing users only (up to 500).");
        if (!ModelState.IsValid)
        {
            input.ProjectId = id;
            input.ProjectName = project.Name;
            var wizard = new ProjectWizardInput();
            await PrepareCreate(wizard, cancellationToken);
            input.AvailableUsers = wizard.AvailableUsers;
            return View(input);
        }
        var grants = await db.UserClaims.Where(claim => claim.ClaimType == ProjectAccess.ClaimType && claim.ClaimValue == id.ToString()).ToListAsync(cancellationToken);
        db.UserClaims.RemoveRange(grants.Where(claim => !input.AssignedUserIds.Contains(claim.UserId)));
        foreach (var userId in input.AssignedUserIds.Except(grants.Select(claim => claim.UserId)))
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = userId, ClaimType = ProjectAccess.ClaimType, ClaimValue = id.ToString() });
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Project.AccessUpdated",
            EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = $"Shared with {input.AssignedUserIds.Count} users." });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Success"] = "Project access updated. Changes apply to the next project request.";
        return RedirectToAction(nameof(Access), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> Deployments(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().Include(project => project.Components).FirstOrDefaultAsync(project => project.Id == id, cancellationToken);
        if (project is null) return NotFound();
        return View(new ProjectDeploymentsView(project,
            await db.DeploymentReleases.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.CreatedAt).Take(50).ToListAsync(cancellationToken),
            await db.DeploymentHistory.AsNoTracking().Where(item => item.ProjectId == id && item.Stage != ArtifactDeploymentWorker.ContextStage).OrderByDescending(item => item.OccurredAt).Take(100).ToListAsync(cancellationToken),
            await db.ProvisioningJobs.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.CreatedAt).Take(50).ToListAsync(cancellationToken),
            configuration.GetValue<bool>("Provisioning:Enabled"), configuration.GetValue<bool>("Deployment:Enabled"), configuration.GetValue<bool>("Deployment:LocalOnly")));
    }

    [HttpGet]
    public async Task<IActionResult> Domains(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(project => project.Id == id, cancellationToken);
        if (project is null) return NotFound();
        var domains = await db.ProjectDomains.AsNoTracking().Where(item => item.ProjectId == id).ToListAsync(cancellationToken);
        var certificates = await db.SslCertificates.AsNoTracking().Where(item => item.ProjectId == id).ToListAsync(cancellationToken);
        var hosts = domains.Select(domain => domain.HostName).Append(project.Domain);
        if (project.ApiSubdomain is { Length: > 0 } apiDomain) hosts = hosts.Append(apiDomain);
        var localOnly = configuration.GetValue<bool>("Deployment:LocalOnly");
        var statuses = await Task.WhenAll(hosts.Distinct(StringComparer.OrdinalIgnoreCase).Select(async host =>
        {
            var domain = domains.FirstOrDefault(item => item.HostName.Equals(host, StringComparison.OrdinalIgnoreCase));
            return new ProjectDomainStatus(host, host.Equals(project.Domain, StringComparison.OrdinalIgnoreCase), domain?.DnsVerifiedAt,
                domain is null ? null : certificates.FirstOrDefault(certificate => certificate.ProjectDomainId == domain.Id),
                await ProjectOverviewService.CheckLocalHttps(host, cancellationToken, sslEnabled: !localOnly && (domain?.SslEnabled ?? project.SslEnabled)));
        }));
        return View(new ProjectDomainsView(project, statuses.ToList()));
    }

    public async Task<IActionResult> CiCd(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(x => x.Domains).Include(x => x.Components).ThenInclude(x => x.NodePackages).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        if (project.UsesComponentRepositories) return RedirectToAction("Index", "Deployment", new { id });
        var buildArguments = await deploymentSettings.ReadDockerBuildArguments(project, cancellationToken);
        var preview = new WorkflowPreview($"{project.Key}.github-actions.yml", workflowGenerator.Generate(project, buildArguments), ["FTP_SERVER", "FTP_PORT"], ["FTP_USERNAME", "FTP_PASSWORD"]);
        return View(preview);
    }

    [HttpGet]
    public async Task<IActionResult> Packages(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(x => x.Components).ThenInclude(x => x.NodePackages).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id });
        var components = project.Components.Where(x => x.Technology is ComponentTechnology.React or ComponentTechnology.Node).ToList();
        ProjectPackagesResult packageResult;
        try { packageResult = await helper.ReadProjectPackagesAsync(new ProjectPackagesRequest(Guid.NewGuid(), id, project.RuntimeKey ?? project.Key, project.Domain), cancellationToken); }
        catch (HelperInvocationException) { packageResult = new(false, "Packages unavailable", "helper-unavailable", "The VPS package reader is unavailable.", []); }
        var repositoryPackages = (packageResult.Packages ?? []).Select(item => new NodePackageDisplay(item.Name, item.Version, item.IsDevDependency)).ToArray();
        var repositoryMessage = packageResult.Succeeded ? null : packageResult.SafeMessage;
        return View(new NodePackagesViewModel { ProjectId = id, ProjectName = project.Name, Components = components, ComponentId = components.FirstOrDefault()?.Id ?? Guid.Empty, RepositoryPackages = repositoryPackages, RepositoryMessage = repositoryMessage });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPackage(Guid id, NodePackagesViewModel input, CancellationToken cancellationToken)
    {
        var component = await db.Components.FirstOrDefaultAsync(x => x.Id == input.ComponentId && x.ProjectId == id && (x.Technology == ComponentTechnology.React || x.Technology == ComponentTechnology.Node), cancellationToken);
        if (component is null) return NotFound();
        var packageName = input.Name.Trim();
        var packageVersion = input.Version.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(packageName, @"^(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            ModelState.AddModelError(nameof(input.Name), "Enter a valid npm package name.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(packageVersion, @"^[A-Za-z0-9*^~<>=|. +\-]+$"))
            ModelState.AddModelError(nameof(input.Version), "Enter a valid npm version or range.");
        if (await db.NodePackages.AnyAsync(x => x.ComponentId == component.Id && x.Name == packageName, cancellationToken))
            ModelState.AddModelError(nameof(input.Name), "This package is already listed for the component.");
        if (!ModelState.IsValid)
        {
            var project = await db.Projects.Include(x => x.Components).ThenInclude(x => x.NodePackages).FirstAsync(x => x.Id == id, cancellationToken);
            input.ProjectId = id; input.ProjectName = project.Name; input.Components = project.Components.Where(x => x.Technology is ComponentTechnology.React or ComponentTechnology.Node).ToList();
            ProjectPackagesResult packageResult;
            try { packageResult = await helper.ReadProjectPackagesAsync(new ProjectPackagesRequest(Guid.NewGuid(), id, project.RuntimeKey ?? project.Key, project.Domain), cancellationToken); }
            catch (HelperInvocationException) { packageResult = new(false, "Packages unavailable", "helper-unavailable", "The VPS package reader is unavailable.", []); }
            input.RepositoryPackages = (packageResult.Packages ?? []).Select(item => new NodePackageDisplay(item.Name, item.Version, item.IsDevDependency)).ToArray();
            input.RepositoryMessage = packageResult.Succeeded ? null : packageResult.SafeMessage;
            return View(nameof(Packages), input);
        }
        db.NodePackages.Add(new NodePackage { ComponentId = component.Id, Name = packageName, Version = packageVersion, IsDevDependency = input.IsDevDependency });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = $"Package {packageName}@{packageVersion} added. Regenerate the CI/CD workflow before deploying.";
        return RedirectToAction(nameof(Packages), new { id });
    }


    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RemovePackage(Guid id, Guid packageId, CancellationToken cancellationToken)
    {
        var package = await db.NodePackages.Include(x => x.Component).FirstOrDefaultAsync(x => x.Id == packageId && x.Component.ProjectId == id, cancellationToken);
        if (package is null) return NotFound();
        db.NodePackages.Remove(package);
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = $"Package {package.Name} removed. Regenerate the CI/CD workflow before deploying.";
        return RedirectToAction(nameof(Packages), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> DownloadWorkflow(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(x => x.Domains).Include(x => x.Components).ThenInclude(x => x.NodePackages).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        if (project.UsesComponentRepositories) return RedirectToAction("Index", "Deployment", new { id });
        var buildArguments = await deploymentSettings.ReadDockerBuildArguments(project, cancellationToken);
        var yaml = workflowGenerator.Generate(project, buildArguments);
        return File(Encoding.UTF8.GetBytes(yaml), "text/yaml", $"{project.Key}.github-actions.yml");
    }

    [HttpPost("/Projects/{id:guid}/Reconfigure"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Reconfigure(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().Include(x => x.Domains).Include(x => x.Components).ThenInclude(x => x.NodePackages)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null || project.MonitoringOnly) return NotFound();
        if (project.UsesComponentRepositories) return RedirectToAction("Index", "Deployment", new { id });
        if (await db.ProvisioningJobs.AnyAsync(x => x.ProjectId == id &&
            (x.Status == ProvisioningJobStatus.Queued || x.Status == ProvisioningJobStatus.Running), cancellationToken))
        {
            TempData["Error"] = "Wait for project provisioning to finish before reconfiguring its deployment files.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var username = await db.DeploymentCredentials.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ProjectId == id && x.Kind == "ftp.username", cancellationToken);
        if (username is null)
        {
            TempData["Error"] = "Provision the project and its deployment account before reconfiguring.";
            return RedirectToAction(nameof(Details), new { id });
        }

        cancellationToken.ThrowIfCancellationRequested();
        ProvisioningResult result;
        try
        {
            var buildArguments = await deploymentSettings.ReadDockerBuildArguments(project, cancellationToken);
            var request = new ProjectReconfigurationRequest(id, project.RuntimeKey ?? project.Key, project.Domain,
                credentialVault.Reveal(username), project.RollbackRetention,
                ProvisioningComponentRequest.ForProject(project), workflowGenerator.Generate(project, buildArguments));
            result = await helper.ReconfigureProjectAsync(request, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not reconfigure deployment files for project {ProjectId}.", id);
            result = new(false, "Reconfiguration failed", "helper-unavailable", "The deployment files could not be updated. Check the panel service journal.");
        }
        db.AuditLogs.Add(new AuditLog
        {
            ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), EntityType = "DeploymentProject", EntityId = id.ToString(),
            Action = result.Succeeded ? "Project.Reconfigured" : "Project.ReconfigurationFailed", SafeDetails = result.SafeMessage
        });
        await db.SaveChangesAsync(CancellationToken.None);
        TempData[result.Succeeded ? "Notice" : "Error"] = result.SafeMessage ?? result.Stage;
        return RedirectToAction(result.Succeeded ? nameof(CiCd) : nameof(Details), new { id });
    }

    private static string? SanitizeUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return value;
        var builder = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty, Query = string.Empty, Fragment = string.Empty };
        return builder.Uri.ToString();
    }
    private static string CreateFtpUsername(DeploymentProject project)
    {
        var key = new string((project.RuntimeKey ?? project.Key).Where(char.IsAsciiLetterOrDigit).Take(12).ToArray());
        var suffix = project.Id.ToString("N")[..8];
        return $"ftp_{key}_{suffix}";
    }

    private static string CreateFtpPassword()
    {
        var random = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        return random.TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
    private static string NormalizePath(string value) => value.Trim().Replace('\\', '/').Trim('/');

    [HttpGet]
    public async Task<IActionResult> FtpCredentials(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });

        var credentialRows = await db.DeploymentCredentials.AsNoTracking()
            .Where(item => item.ProjectId == id && (item.Kind == "ftp.username" || item.Kind == "ftp.password"))
            .ToDictionaryAsync(item => item.Kind, cancellationToken);
        var latestJob = await db.ProvisioningJobs.AsNoTracking().Where(item => item.ProjectId == id).OrderByDescending(item => item.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        var isProvisioned = latestJob?.Status == ProvisioningJobStatus.Succeeded;
        if (!credentialRows.TryGetValue("ftp.username", out var username) || !credentialRows.TryGetValue("ftp.password", out var password))
            return View(new FtpCredentialsViewModel(project.Id, project.Name, project.Environment, null, null, isProvisioned, false, "FTP credentials have not been generated."));

        var revealedUsername = credentialVault.Reveal(username);
        var revealedPassword = credentialVault.Reveal(password);
        var actor = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        db.AuditLogs.Add(new AuditLog { ActorUserId = actor, Action = "Project.FtpCredentialsViewed", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = "Viewed project FTP credentials." });
        await db.SaveChangesAsync(cancellationToken);
        Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        Response.Headers.Pragma = "no-cache";
        return View(new FtpCredentialsViewModel(project.Id, project.Name, project.Environment, revealedUsername, revealedPassword, isProvisioned, latestJob is null || latestJob.Status == ProvisioningJobStatus.Failed || latestJob.Stage.StartsWith("Provisioned; HTTPS pending"), latestJob?.Stage ?? "Setup not requested"));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateFtpCredentials(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(item => item.Components).FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        if (await db.DeploymentCredentials.AnyAsync(item => item.ProjectId == id && (item.Kind == "ftp.username" || item.Kind == "ftp.password"), cancellationToken))
            return RedirectToAction(nameof(FtpCredentials), new { id });

        try
        {
            db.DeploymentCredentials.Add(credentialVault.Protect(project.Id, "ftp.username", CreateFtpUsername(project)));
            db.DeploymentCredentials.Add(credentialVault.Protect(project.Id, "ftp.password", CreateFtpPassword()));
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(FtpCredentials), new { id });
        }
        var job = new ProvisioningJob { Project = project };
        db.ProvisioningJobs.Add(job);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = "Project.FtpCredentialsGenerated", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = "Generated a unique project FTP account credential pair." });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = "Project FTP credentials generated and provisioning queued.";
        return RedirectToAction(nameof(FtpCredentials), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RetryProvisioning(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(item => item.Components).FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        var hasCredentials = await db.DeploymentCredentials.AnyAsync(item => item.ProjectId == id && (item.Kind == "ftp.username" || item.Kind == "ftp.password"), cancellationToken);
        if (!hasCredentials) return RedirectToAction(nameof(FtpCredentials), new { id });
        var latest = await db.ProvisioningJobs.Where(item => item.ProjectId == id).OrderByDescending(item => item.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (latest?.Status is ProvisioningJobStatus.Queued or ProvisioningJobStatus.Running || (latest?.Status == ProvisioningJobStatus.Succeeded && !latest.Stage.StartsWith("Provisioned; HTTPS pending")))
            return RedirectToAction(nameof(FtpCredentials), new { id });
        var job = new ProvisioningJob { Project = project };
        db.ProvisioningJobs.Add(job);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = "Project.ProvisioningRetried", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = "Queued a project provisioning retry." });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = "Project setup queued again.";
        return RedirectToAction(nameof(FtpCredentials), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id });
        if (await db.DeploymentReleases.AnyAsync(release => release.ProjectId == id && ArtifactDeploymentWorker.PendingStatuses.Contains(release.Status), cancellationToken))
        {
            TempData["Error"] = "Wait for the current deployment to finish before deleting this project.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var username = await db.DeploymentCredentials.AsNoTracking()
            .Where(item => item.ProjectId == id && item.Kind == "ftp.username")
            .Select(item => item)
            .FirstOrDefaultAsync(cancellationToken);
        ProjectDeletionResult result;
        try
        {
            var ftpUsername = username is null ? CreateFtpUsername(project) : credentialVault.Reveal(username);
            result = await helper.DeleteProjectAsync(new ProjectDeletionRequest(Guid.NewGuid(), project.Id, project.RuntimeKey ?? project.Key, project.Domain, ftpUsername), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not start project cleanup for {ProjectId}.", id);
            TempData["Error"] = ex is HelperInvocationException ? ex.Message : "Project cleanup could not be started. Check the panel service journal.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.ArchiveFileName))
        {
            TempData["Error"] = result.SafeMessage ?? "Project files were not deleted because the backup could not be created.";
            return RedirectToAction(nameof(Details), new { id });
        }

        db.DeploymentCredentials.RemoveRange(db.DeploymentCredentials.Where(item => item.ProjectId == id));
        db.DeploymentHistory.RemoveRange(db.DeploymentHistory.Where(item => item.ProjectId == id));
        db.SslCertificates.RemoveRange(db.SslCertificates.Where(item => item.ProjectId == id));
        db.UserClaims.RemoveRange(db.UserClaims.Where(claim => claim.ClaimType == ProjectAccess.ClaimType && claim.ClaimValue == id.ToString()));
        db.Projects.Remove(project);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = "Project.Deleted", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = "Project files were archived for seven days, then removed with FTP and system service resources." });
        await db.SaveChangesAsync(cancellationToken);
        TempData["Notice"] = "Project deleted. Its backup is available for seven days.";
        TempData["ArchiveFileName"] = result.ArchiveFileName;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ControlServices(Guid id, string action, CancellationToken cancellationToken)
    {
        var project = await db.Projects.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id });
        if (action is not ("start" or "stop" or "restart")) return BadRequest();

        ProjectServiceControlResult result;
        try
        {
            result = await helper.ControlProjectAsync(new ProjectServiceControlRequest(Guid.NewGuid(), id, project.RuntimeKey ?? project.Key, project.Domain, action), cancellationToken);
        }
        catch (Exception)
        {
            TempData["Error"] = "The project service action could not be started. Check the panel service journal.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (!result.Succeeded) TempData["Error"] = result.SafeMessage ?? "The project services could not be changed.";
        else
        {
            db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = $"Project.Services.{action}", EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = $"Requested project service action: {action}." });
            await db.SaveChangesAsync(cancellationToken);
            TempData["Notice"] = result.SafeMessage ?? $"Project services {action} request completed.";
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet("/Projects/DownloadArchive/{fileName}")]
    public IActionResult DownloadArchive(string fileName)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(fileName, "^[a-f0-9-]+\\.zip$")) return NotFound();
        var root = configuration["Provisioning:ArchiveRoot"] ?? "/srv/vps-panel/archives";
        var path = Path.Combine(root, fileName);
        var createdAt = System.IO.File.Exists(path) ? new DateTimeOffset(System.IO.File.GetCreationTimeUtc(path), TimeSpan.Zero) : DateTimeOffset.MinValue;
        if (!System.IO.File.Exists(path) || DateTimeOffset.UtcNow - createdAt > TimeSpan.FromDays(7))
            return NotFound();
        return PhysicalFile(path, "application/zip", fileName, enableRangeProcessing: true);
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> EnvironmentVariables(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().Include(x => x.Components).ThenInclude(x => x.NodePackages).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        var stored = await db.DeploymentCredentials.AsNoTracking().FirstOrDefaultAsync(x => x.ProjectId == id && x.Kind == "app.environment", cancellationToken);
        var values = stored is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(credentialVault.Reveal(stored)) ?? new();
        return View(new EnvironmentVariablesViewModel(id, project.Name, values.Keys.Order().ToArray()) {
            RequiredKeys = string.Join(", ", await deploymentSettings.Read<string[]>(id, ProjectDeploymentSettings.RequiredKind, cancellationToken) ?? []) });
    }

    [HttpPost, ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> EnvironmentVariables(EnvironmentVariablesViewModel input, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(x => x.Components).FirstOrDefaultAsync(x => x.Id == input.ProjectId, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        if (await db.DeploymentReleases.AnyAsync(r => r.ProjectId == project.Id && ArtifactDeploymentWorker.PendingStatuses.Contains(r.Status), cancellationToken))
        {
            TempData["Error"] = "Wait for the current deployment to finish before changing runtime variables.";
            return RedirectToAction(nameof(EnvironmentVariables), new { id = project.Id });
        }
        var row = await db.DeploymentCredentials.FirstOrDefaultAsync(x => x.ProjectId == input.ProjectId && x.Kind == "app.environment", cancellationToken);
        var values = row is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(credentialVault.Reveal(row)) ?? new();
        var changes = ParseEnvironmentVariables(input.Changes, out var error);
        if (error is not null) ModelState.AddModelError(nameof(input.Changes), error);
        var existingKeys = values.Keys.Order().ToArray();
        string[] required = [];
        try { required = ProjectDeploymentSettings.ParseNames(input.RequiredKeys); }
        catch (ArgumentException ex) { ModelState.AddModelError(nameof(input.RequiredKeys), ex.Message); }
        var removals = (input.RemoveKeys ?? "").Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var key in removals)
        {
            if (!IsEnvironmentKey(key)) ModelState.AddModelError(nameof(input.RemoveKeys), "A variable selected for removal has an invalid name.");

        }
        values = EnvironmentVariableUpdates.Apply(values, changes, removals);
        if (values.Count > 200) ModelState.AddModelError(nameof(input.Changes), "A project can have at most 200 environment variables.");
        if (!ModelState.IsValid) { input.Changes = ""; ModelState.SetModelValue(nameof(input.Changes), "", ""); input.ProjectName = project.Name; input.ExistingKeys = existingKeys; return View(input); }

        try
        {
            if (values.Count == 0) { if (row is not null) db.DeploymentCredentials.Remove(row); }
            else
            {
                var protectedValue = credentialVault.Protect(project.Id, "app.environment", JsonSerializer.Serialize(values));
                if (row is null) db.DeploymentCredentials.Add(protectedValue);
                else { row.KeyId = protectedValue.KeyId; row.Ciphertext = protectedValue.Ciphertext; row.Nonce = protectedValue.Nonce; row.AuthenticationTag = protectedValue.AuthenticationTag; row.RotatedAt = DateTimeOffset.UtcNow; }
            }
            await deploymentSettings.Write(project.Id, ProjectDeploymentSettings.RequiredKind, required, cancellationToken);
            db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value, Action = "Project.EnvironmentVariablesUpdated", EntityType = "DeploymentProject", EntityId = project.Id.ToString(), SafeDetails = $"Updated {values.Count} application environment variable names." });
            await db.SaveChangesAsync(cancellationToken);
            var missing = ProjectDeploymentSettings.MissingVariables(required, values);
            if (input.ApplyNow && missing.Count == 0)
            {
                var result = await environmentApplier.Apply(project, values, cancellationToken);
                TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "Environment variables saved and applied. Existing project services restarted." : result.SafeMessage;
            }
            else TempData["Notice"] = missing.Count > 0 ? "Values saved. Deployment is blocked until required variables are set: " + string.Join(", ", missing)
                : "Environment variables saved for the next deployment. Use Save and apply to update services now.";
            return RedirectToAction(nameof(EnvironmentVariables), new { id = project.Id });
        }
        catch (InvalidOperationException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(EnvironmentVariables), new { id = project.Id }); }
    }

    private static Dictionary<string, string> ParseEnvironmentVariables(string? text, out string? error)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        error = null;
        foreach (var line in (text ?? "").Split('\n'))
        {
            var item = line.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(item) || item.TrimStart().StartsWith('#')) continue;
            var separator = item.IndexOf('=');
            if (separator <= 0) { error = "Use one KEY=value variable per line."; return values; }
            var key = item[..separator].Trim(); var value = item[(separator + 1)..];
            if (!IsEnvironmentKey(key) || value.Contains('\0') || value.Length > 8192) { error = "Variable names must use letters, digits, and underscores and values must be at most 8 KB per line."; return values; }
            if (!values.TryAdd(key, value)) { error = $"The variable {key} appears more than once."; return values; }
            if (values.Count > 200) { error = "A project can have at most 200 environment variables."; return values; }
        }
        return values;
    }
    private static bool IsEnvironmentKey(string key) => System.Text.RegularExpressions.Regex.IsMatch(key, @"^[A-Za-z_][A-Za-z0-9_]{0,127}$");

    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects.Include(x => x.Domains).Include(x => x.Components).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return RedirectToAction("Project", "Monitoring", new { id = project.Id });
        return View(await overviewService.Get(project, User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty, cancellationToken));
    }
}








using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Web.Controllers;

public sealed record ManagedComposeCard(Guid Id, string Name, string ApiDomain, string WebDomain, ManagedComposeJob? Job, ComposeDeploymentStatus? Status);
public sealed record ManagedComposeDeleteView(Guid Id, string Name);
public sealed record ComposeDeploymentsView(IReadOnlyList<ComposeDeploymentProfile> Profiles, bool Enabled, string? Error,
    IReadOnlyList<ManagedComposeCard> Managed);

[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ComposeDeploymentsController(ApplicationDbContext db, IProvisioningHelperClient helper, IConfiguration configuration,
    ManagedComposeSettings managed, ProjectDeploymentSettings settings, DeploymentRequests requests) : Controller
{
    private bool DeploymentEnabled => configuration.GetValue<bool>("Deployment:Enabled");

    [HttpGet("/ComposeDeployments")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var profiles = await managed.List<ManagedComposeProfile>(ManagedComposeSettings.ProfileKind, ct);
        var jobs = await managed.List<ManagedComposeJob>(ManagedComposeSettings.PendingKind, ct);
        var results = await managed.List<ManagedComposeJob>(ManagedComposeSettings.ResultKind, ct);
        using var statusDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        statusDeadline.CancelAfter(TimeSpan.FromSeconds(3));
        var serverProfiles = LoadServerProfiles(statusDeadline.Token, ct);
        var cards = await Task.WhenAll(profiles.Select(async profile =>
        {
            var job = jobs.SingleOrDefault(item => item.ProfileId == profile.Id) ?? results.SingleOrDefault(item => item.ProfileId == profile.Id);
            var status = job?.State is "Activating" or "Failed" ? await LoadStatus(job, statusDeadline.Token, ct) : null;
            return new ManagedComposeCard(profile.Id, profile.Name, profile.Api.Domain, profile.Web.Domain, job, status);
        }));
        var result = await serverProfiles;
        return View(new ComposeDeploymentsView(result.Profiles ?? [], DeploymentEnabled,
            result.Succeeded ? null : result.SafeMessage ?? "Compose profiles are unavailable.", cards));
    }

    private async Task<ComposeProfilesResult> LoadServerProfiles(CancellationToken deadline, CancellationToken requestAborted)
    {
        try
        {
            return await helper.ReadComposeProfilesAsync(deadline);
        }
        catch (HelperInvocationException ex)
        {
            return new(false, ex.Message, null);
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            return new(false, "VPS status is temporarily unavailable. You can still view and edit saved stacks.", null);
        }
    }

    private async Task<ComposeDeploymentStatus?> LoadStatus(ManagedComposeJob job, CancellationToken deadline, CancellationToken requestAborted)
    {
        try
        {
            var server = (await helper.ReadManagedComposeStatusAsync(job.ProfileId, deadline)).Status;
            return server?.RunId == job.Id.ToString("N") ? server : null;
        }
        catch (HelperInvocationException) { return null; }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested) { return null; }
    }

    [HttpGet("/ComposeDeployments/New")]
    public IActionResult Create() => View("Configure", new ManagedComposeInput());

    [HttpGet("/ComposeDeployments/Manage/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var profile = await settings.Read<ManagedComposeProfile>(id, ManagedComposeSettings.ProfileKind, ct);
        if (profile is null) return NotFound();
        ViewBag.ProfileId = id;
        return View("Configure", new ManagedComposeInput
        {
            Name = profile.Name, Https = profile.Https, Api = InputFor(profile.Api), Web = InputFor(profile.Web),
            DatabaseName = profile.Database?.Name, BootstrapSqlPath = profile.Database?.BootstrapSqlPath,
            UploadsPath = profile.UploadsPath, LogsPath = profile.LogsPath, VolumeOwner = profile.VolumeOwner,
            MigrationCommand = ToArguments(profile.Migration?.Command), MigrationEntrypoint = ToArguments(profile.Migration?.Entrypoint),
            SetupCommand = ToArguments(profile.Setup?.Command), SetupEntrypoint = ToArguments(profile.Setup?.Entrypoint)
        });
    }

    [HttpPost("/ComposeDeployments/Save/{id:guid?}"), ConfigurationWrite]
    public async Task<IActionResult> Save(Guid? id, ManagedComposeInput input, CancellationToken ct)
    {
        ManagedComposeProfile? previous = null;
        if (id is { } editId)
        {
            previous = await settings.Read<ManagedComposeProfile>(editId, ManagedComposeSettings.ProfileKind, ct);
            if (previous is null) return NotFound();
            if (await settings.Read<ManagedComposeJob>(editId, ManagedComposeSettings.PendingKind, ct) is not null)
            {
                TempData["Error"] = "Wait for the current deployment before changing this stack.";
                return RedirectToAction(nameof(Index));
            }
        }
        if (ModelState.IsValid)
        {
            try
            {
                var profile = ManagedComposeSettings.Parse(input, previous);
                var others = await managed.List<ManagedComposeProfile>(ManagedComposeSettings.ProfileKind, ct);
                var domains = new[] { profile.Api.Domain, profile.Web.Domain };
                var ports = new[] { profile.Api.HostPort, profile.Web.HostPort };
                if (await ProjectDomainRules.IsAssignedElsewhereAsync(db, null, domains, ct) ||
                    others.Where(item => item.Id != profile.Id).Any(item => domains.Contains(item.Api.Domain) || domains.Contains(item.Web.Domain)))
                    throw new ArgumentException("A domain is assigned to another project.");
                if (await db.Components.AnyAsync(component => component.Port.HasValue && ports.Contains(component.Port.Value), ct) ||
                    others.Where(item => item.Id != profile.Id).Any(item => ports.Contains(item.Api.HostPort) || ports.Contains(item.Web.HostPort)))
                    throw new ArgumentException("A VPS port is assigned to another project.");
                await settings.Write(profile.Id, ManagedComposeSettings.ProfileKind, profile, ct);
                await db.SaveChangesAsync(ct);
                TempData["Success"] = "Compose stack saved. Deploy it to build the API and web images.";
                return RedirectToAction(nameof(Index));
            }
            catch (ArgumentException ex) { ModelState.AddModelError("", ex.Message); }
        }
        input.Api.Environment = input.Web.Environment = input.MigrationEnvironment = input.SetupEnvironment = null;
        foreach (var field in new[] { "Api.Environment", "Web.Environment", nameof(input.MigrationEnvironment), nameof(input.SetupEnvironment) })
            ModelState.SetModelValue(field, "", "");
        ViewBag.ProfileId = id;
        return View("Configure", input);
    }

    [HttpPost("/ComposeDeployments/Manage/{id:guid}/Deploy"), EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Deploy(Guid id, CancellationToken ct)
    {
        var profile = await settings.Read<ManagedComposeProfile>(id, ManagedComposeSettings.ProfileKind, ct);
        if (profile is null) return NotFound();
        if (await settings.Read<ManagedComposeJob>(id, ManagedComposeSettings.PendingKind, ct) is not null)
        {
            TempData["Notice"] = "This stack is already deploying.";
            return RedirectToAction(nameof(Index));
        }
        try
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            await requests.AuthorizeRepositories([profile.Api.RepositoryUrl, profile.Web.RepositoryUrl], actor, ct);
            var job = new ManagedComposeJob(Guid.NewGuid(), id, actor, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
            await settings.Write(id, ManagedComposeSettings.PendingKind, job, ct);
            db.AuditLogs.Add(new AuditLog { ActorUserId = actor, Action = "Compose.BuildRequested", EntityType = "ComposeProfile", EntityId = id.ToString(),
                SafeDetails = "Queued GitHub builds for API and web." });
            await db.SaveChangesAsync(ct);
            TempData["Success"] = "GitHub builds queued for API and web.";
        }
        catch (GitHubException ex) { TempData["Error"] = ex.Message; }
        catch (HttpRequestException) { TempData["Error"] = "GitHub could not be reached. Try again."; }
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("/ComposeDeployments/Manage/{id:guid}/Delete")]
    public async Task<IActionResult> ConfirmDelete(Guid id, CancellationToken ct)
    {
        var profile = await settings.Read<ManagedComposeProfile>(id, ManagedComposeSettings.ProfileKind, ct);
        if (profile is null) return NotFound();
        if (await settings.Read<ManagedComposeJob>(id, ManagedComposeSettings.PendingKind, ct) is not null)
        {
            TempData["Error"] = "Wait for the current deployment to finish before deleting this stack.";
            return RedirectToAction(nameof(Index));
        }
        return View(new ManagedComposeDeleteView(id, profile.Name));
    }

    [HttpPost("/ComposeDeployments/Manage/{id:guid}/Delete"), EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (await settings.Read<ManagedComposeProfile>(id, ManagedComposeSettings.ProfileKind, ct) is null) return NotFound();
        if (await settings.Read<ManagedComposeJob>(id, ManagedComposeSettings.PendingKind, ct) is not null)
        {
            TempData["Error"] = "Wait for the current deployment to finish before deleting this stack.";
            return RedirectToAction(nameof(Index));
        }

        ProvisioningResult result;
        try { result = await helper.DeleteManagedComposeAsync(id, ct); }
        catch (HelperInvocationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
        if (!result.Succeeded)
        {
            TempData["Error"] = result.SafeMessage ?? "The stack could not be deleted from the VPS.";
            return RedirectToAction(nameof(Index));
        }

        await settings.Write<ManagedComposeProfile>(id, ManagedComposeSettings.ProfileKind, null, CancellationToken.None);
        await settings.Write<ManagedComposeJob>(id, ManagedComposeSettings.ResultKind, null, CancellationToken.None);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            Action = "Compose.Deleted", EntityType = "ComposeProfile", EntityId = id.ToString(), SafeDetails = "Removed managed Compose services and routes." });
        await db.SaveChangesAsync(CancellationToken.None);
        TempData["Success"] = "Compose stack deleted.";
        return RedirectToAction(nameof(Index));
    }

    private static ComposeImageInput InputFor(ManagedComposeImage image) => new()
    {
        RepositoryUrl = image.RepositoryUrl, Branch = image.Branch, SourceDirectory = image.SourceDirectory, Dockerfile = image.Dockerfile,
        Domain = image.Domain, HostPort = image.HostPort, ContainerPort = image.ContainerPort, ReadinessPath = image.ReadinessPath,
        ReadinessStatus = image.ReadinessStatus, BuildArguments = string.Join('\n', image.BuildArguments.Select(pair => $"{pair.Key}={pair.Value}")),
        BuildTarget = image.BuildTarget, Command = ToArguments(image.Command), Entrypoint = ToArguments(image.Entrypoint)
    };

    private static string? ToArguments(string[]? args) => args is null ? null : System.Text.Json.JsonSerializer.Serialize(args);

    [HttpPost("/ComposeDeployments/{key}/Start"), EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Start(string key, CancellationToken ct)
    {
        if (!ProjectConfigurationValidator.IsProjectKey(key)) return BadRequest();
        if (!DeploymentEnabled)
        {
            TempData["Error"] = "Enable deployment on this panel before starting a Compose release.";
            return RedirectToAction(nameof(Index));
        }
        try
        {
            var result = await helper.StartComposeDeploymentAsync(new ComposeDeployRequest(key), ct);
            TempData[result.Succeeded ? "Notice" : "Error"] = result.SafeMessage ?? result.Stage;
            if (result.Succeeded)
            {
                db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
                    Action = "Compose.DeploymentRequested", EntityType = "ComposeProfile", EntityId = key,
                    SafeDetails = "Requested a server-managed Compose deployment." });
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (HelperInvocationException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Index));
    }
}

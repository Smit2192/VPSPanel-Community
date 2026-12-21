using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken]
public sealed class PanelSettingsController(ApplicationDbContext db) : Controller
{
    [HttpGet("/Settings")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var value = await db.MonitoringConfigurations.AsNoTracking().Select(x => (int?)x.MaxArtifactMiB).FirstOrDefaultAsync(ct);
        return View(new PanelSettingsInput { MaxArtifactMiB = value ?? ArtifactSizeLimits.DefaultMiB });
    }

    [HttpPost("/Settings")]
    public async Task<IActionResult> Index(PanelSettingsInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(input);
        var settings = await db.MonitoringConfigurations.FirstOrDefaultAsync(ct);
        if (settings is null) db.MonitoringConfigurations.Add(settings = new MonitoringConfiguration());
        settings.MaxArtifactMiB = input.MaxArtifactMiB;
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Panel.ArtifactLimitUpdated", EntityType = "PanelSettings", SafeDetails = $"Artifact limit set to {input.MaxArtifactMiB} MiB." });
        await db.SaveChangesAsync(ct);
        TempData["Notice"] = "Deployment settings saved.";
        return RedirectToAction(nameof(Index));
    }
}

public sealed class PanelSettingsInput
{
    [Range(ArtifactSizeLimits.MinimumMiB, ArtifactSizeLimits.MaximumMiB, ErrorMessage = "Choose a limit from {1} to {2} MiB.")]
    public int MaxArtifactMiB { get; set; } = ArtifactSizeLimits.DefaultMiB;
}

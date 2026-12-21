using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

public sealed record ProjectFilesView(Guid ProjectId, string ProjectName, string Path,
    IReadOnlyList<ProjectFileEntry> Entries, string? Content, string? ContentHash, bool Truncated, string? Error,
    IReadOnlyList<DeploymentComponent>? Components = null, Guid? ComponentId = null);

[Authorize(Roles = "Administrators")]
public sealed class ProjectFilesController(ApplicationDbContext db, IProvisioningHelperClient helper) : Controller
{
    [HttpGet("/Projects/{id:guid}/Files")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(Guid id, string? path, CancellationToken cancellationToken, Guid? componentId = null)
    {
        var project = await db.Projects.AsNoTracking().Include(item => item.Components).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        if (project.MonitoringOnly) return NotFound();
        var components = project.UsesComponentRepositories ? project.Components : null;
        componentId ??= components?.FirstOrDefault()?.Id;
        if (componentId.HasValue && components?.Any(component => component.Id == componentId) != true) return NotFound();
        var relative = path ?? string.Empty;
        if (relative.Length > 512) return BadRequest();
        ProjectFilesResult result;
        try
        {
            result = await helper.ReadProjectFilesAsync(new ProjectFilesRequest(Guid.NewGuid(), id, project.RuntimeKey ?? project.Key, project.Domain, relative,
                ComponentId: componentId), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException)
        {
            result = new(false, "Files unavailable", "helper-unavailable", "The project file reader is unavailable on this server.", null, null, false);
        }
        var hash = result.Content is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(result.Content)));
        return View(new ProjectFilesView(id, project.Name, relative, result.Entries ?? [], result.Content, hash, result.Truncated,
            result.Succeeded ? null : result.SafeMessage ?? "Project files are unavailable.", components, componentId));
    }

    [HttpPost("/Projects/{id:guid}/Files"), ValidateAntiForgeryToken, RequestSizeLimit(262144)]
    public async Task<IActionResult> Save(Guid id, string path, string content, string expectedHash, CancellationToken cancellationToken, Guid? componentId = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || content is null || Encoding.UTF8.GetByteCount(content) > 131072
            || expectedHash is null || expectedHash.Length != 64) return BadRequest();
        var project = await db.Projects.AsNoTracking().Include(item => item.Components).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null || project.MonitoringOnly) return NotFound();
        if (project.UsesComponentRepositories ? !project.Components.Any(component => component.Id == componentId) : componentId.HasValue)
            return NotFound();
        try
        {
            var result = await helper.SaveProjectFileAsync(new ProjectFileSaveRequest(Guid.NewGuid(), id, project.RuntimeKey ?? project.Key, project.Domain,
                path, content, expectedHash, ComponentId: componentId), cancellationToken);
            if (!result.Succeeded) TempData["Error"] = result.SafeMessage ?? "The file could not be saved.";
            else
            {
                db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Project.FileSaved",
                    EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = $"Edited project file {path}; backup {result.BackupId}." });
                await db.SaveChangesAsync(cancellationToken);
                TempData["Success"] = "File saved. Restart the project service if this file is loaded at startup.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException) { TempData["Error"] = "The file editor is unavailable on this server."; }
        return RedirectToAction(nameof(Index), new { id, path, componentId });
    }
}

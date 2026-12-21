using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WorkspaceController(ApplicationDbContext db, ProjectAccess access) : Controller
{
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (User.IsInRole("Administrators")) return RedirectToAction("Index", "Projects");
        var ids = await access.AllowedIds(User, cancellationToken);
        return View(await db.Projects.AsNoTracking().Where(project => ids.Contains(project.Id)).OrderBy(project => project.Name).ToListAsync(cancellationToken));
    }

    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        if (!User.IsInRole("Administrators") && !(await access.AllowedIds(User, cancellationToken)).Contains(id)) return NotFound();
        var project = await db.Projects.AsNoTracking().Include(project => project.Components).FirstOrDefaultAsync(project => project.Id == id, cancellationToken);
        if (project is null) return NotFound();
        return View(new AssignedProjectDetails(project,
            await db.ProjectHealthChecks.AsNoTracking().Where(check => check.ProjectId == id).OrderByDescending(check => check.CheckedAt).Take(30).ToListAsync(cancellationToken),
            await db.MonitoringAlerts.AsNoTracking().Where(alert => alert.ProjectId == id && alert.Status == "Active").OrderByDescending(alert => alert.UpdatedAt).Take(30).ToListAsync(cancellationToken)));
    }
}

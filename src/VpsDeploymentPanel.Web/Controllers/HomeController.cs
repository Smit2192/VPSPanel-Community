using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;

namespace VpsDeploymentPanel.Web.Controllers;

public class HomeController(ApplicationDbContext db) : Controller
{
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (!User.IsInRole("Administrators")) return RedirectToAction("Index", "Workspace");
        ViewBag.ProjectCount = await db.Projects.CountAsync(cancellationToken);
        ViewBag.ActiveAlerts = await db.MonitoringAlerts.CountAsync(alert => alert.Status == "Active", cancellationToken);
        ViewBag.ActiveDeployments = await db.ProvisioningJobs.CountAsync(job => job.Status == VpsDeploymentPanel.Web.Models.ProvisioningJobStatus.Running, cancellationToken);
        ViewBag.RecentProjects = await db.Projects.OrderByDescending(project => project.CreatedAt).Take(6).ToListAsync(cancellationToken);
        ViewBag.SystemMetrics = await db.SystemMetricSnapshots.OrderByDescending(metric => metric.CollectedAt).FirstOrDefaultAsync(cancellationToken);
        ViewBag.CollectionError = (await db.MonitoringConfigurations.FirstOrDefaultAsync(cancellationToken))?.LastCollectorError;
        ViewBag.RefreshSeconds = (await db.MonitoringConfigurations.FirstOrDefaultAsync(cancellationToken))?.DashboardRefreshSeconds ?? 30;
        return View();
    }

    public IActionResult Privacy() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View(new VpsDeploymentPanel.Web.Models.ErrorViewModel { RequestId = System.Diagnostics.Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}

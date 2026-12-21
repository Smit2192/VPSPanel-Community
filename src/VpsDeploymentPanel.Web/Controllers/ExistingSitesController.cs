using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
namespace VpsDeploymentPanel.Web.Controllers;
[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken]
public sealed class ExistingSitesController(ApplicationDbContext db) : Controller
{
    public async Task<IActionResult> Index(CancellationToken token) => View(await db.Projects.AsNoTracking().Where(p => p.RepositoryUrl == "").OrderBy(p => p.Name).ToListAsync(token));
    [HttpGet]
    public async Task<IActionResult> Configure(Guid? id, CancellationToken token)
    {
        if (id is null) return View(new ExistingSiteInput());
        var project = await db.Projects.Include(p => p.Components).Include(p => p.Domains).FirstOrDefaultAsync(p => p.Id == id && p.RepositoryUrl == "", token);
        return project is null ? NotFound() : View(new ExistingSiteInput { Id = id, Name = project.Name, HealthCheckUrl = project.Components.FirstOrDefault()?.HealthCheckUrl ?? "" });
    }
    [HttpPost]
    public async Task<IActionResult> Configure(ExistingSiteInput input, CancellationToken token)
    {
        var valid = Uri.TryCreate(input.HealthCheckUrl?.Trim(), UriKind.Absolute, out var url) && url.Scheme == "https" && url.IsDefaultPort && string.IsNullOrEmpty(url.UserInfo) && string.IsNullOrEmpty(url.Fragment) && Uri.CheckHostName(url.Host) == UriHostNameType.Dns && url.Host.Contains('.');
        if (!valid) ModelState.AddModelError(nameof(input.HealthCheckUrl), "Enter a public HTTPS URL on port 443, such as https://example.com/health. Use the final URL; redirects are not followed.");
        var name = input.Name?.Trim() ?? "";
        if (name.Length == 0) ModelState.AddModelError(nameof(input.Name), "Enter a site name.");
        if (await db.Projects.AnyAsync(p => p.Id != input.Id && (p.NameNormalized == name.ToUpperInvariant() || (valid && (p.Domain == url!.Host || p.ApiSubdomain == url.Host))), token)) ModelState.AddModelError("", "That name or domain is already registered.");
        if (valid && await ProjectDomainRules.IsAssignedElsewhereAsync(db, input.Id, [url!.IdnHost], token)) ModelState.AddModelError("", "That domain is already registered.");
        if (!ModelState.IsValid) return View(input);
        DeploymentProject project;
        if (input.Id is Guid id)
        {
            var existing = await db.Projects.Include(p => p.Components).Include(p => p.Domains).FirstOrDefaultAsync(p => p.Id == id && p.RepositoryUrl == "", token);
            if (existing is null) return NotFound();
            project = existing;
        }
        else
        {
            project = new DeploymentProject { Name = name, Domain = url!.IdnHost, RepositoryUrl = "", Key = "monitor-" + Guid.NewGuid().ToString("N"), SslEnabled = true };
            db.Projects.Add(project);
        }
        project.Name = name; project.NameNormalized = name.ToUpperInvariant(); project.Domain = url!.IdnHost;
        var primary = project.Domains.FirstOrDefault(x => x.IsPrimary);
        var selected = project.Domains.FirstOrDefault(x => x.HostName == project.Domain);
        if (selected is not null)
        {
            if (primary is not null) primary.IsPrimary = false;
            selected.IsPrimary = true;
        }
        else if (primary is null) db.ProjectDomains.Add(new ProjectDomain { Project = project, HostName = project.Domain, IsPrimary = true, SslEnabled = true });
        else if (primary.HostName != project.Domain)
        {
            primary.HostName = project.Domain;
            primary.DnsVerifiedAt = null;
            primary.HealthStatus = "Unchecked";
            primary.LastHealthCheckAt = null;
            primary.LastHttpStatusCode = null;
        }
        var component = project.Components.FirstOrDefault();
        if (component is null)
        {
            component = new DeploymentComponent { Name = "Website", Technology = ComponentTechnology.Static, SourceDirectory = ".", OutputDirectory = ".", DeploymentDestination = project.Key };
            project.Components.Add(component);
        }
        component.HealthCheckUrl = url.AbsoluteUri;
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Monitoring.ExistingSiteConfigured", EntityType = "DeploymentProject", EntityId = project.Id.ToString(), SafeDetails = "Saved existing site monitoring configuration." });
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException)
        {
            ModelState.AddModelError("", "The site could not be saved. Check for a duplicate name or domain and try again.");
            return View(input);
        }
        TempData["Notice"] = "Site saved. Health checks start on the next monitoring cycle.";
        return RedirectToAction("Project", "Monitoring", new { id = project.Id });
    }
}

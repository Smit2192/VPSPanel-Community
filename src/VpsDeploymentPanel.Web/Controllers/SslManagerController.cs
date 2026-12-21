using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize(Roles = "Administrators")]
public sealed class SslManagerController(ApplicationDbContext db) : Controller
{
    [HttpGet("/SslManager")]
    public async Task<IActionResult> Index(string? q, CancellationToken cancellationToken)
    {
        var search = q?.Trim() ?? "";
        if (search.Length > 253) search = search[..253];
        var domains = db.ProjectDomains.AsNoTracking();
        if (search.Length > 0)
            domains = domains.Where(domain => domain.HostName.Contains(search) || domain.Project.Name.Contains(search));

        var rows = await (from domain in domains
                          join certificate in db.SslCertificates.AsNoTracking() on domain.Id equals certificate.ProjectDomainId into certificates
                          from certificate in certificates.DefaultIfEmpty()
                          orderby domain.Project.Name, domain.IsPrimary descending, domain.HostName
                          select new SslManagerRow(domain, domain.Project.Name, domain.Project.RepositoryUrl == "", certificate))
            .ToListAsync(cancellationToken);
        return View(new SslManagerViewModel(search, rows));
    }
}

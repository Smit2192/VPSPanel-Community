using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
namespace VpsDeploymentPanel.Web.Controllers;
[Authorize(Roles="Administrators"),AutoValidateAntiforgeryToken,ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class ProjectImportController(ApplicationDbContext db,ProjectConfigurationValidator validator,DeploymentCredentialVault vault,IDataProtectionProvider protection) : Controller
{
    private sealed record PreviewEnvelope(string Actor,DateTimeOffset Expires,string Json);
    private string Actor=>User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private IDataProtector Protector=>protection.CreateProtector("ProjectConfigurationImport.v1");
    [HttpGet("/Projects/ImportConfiguration")]
    public IActionResult Index()=>View();
    [HttpPost("/Projects/ImportConfiguration/Preview"),RequestSizeLimit(1100000),RequestFormLimits(MultipartBodyLengthLimit=1100000)]
    public async Task<IActionResult> Preview(IFormFile? configuration,CancellationToken token)
    {
        try
        {
            if(configuration is null || configuration.Length is <1 or >ProjectConfigurationImport.MaxBytes) throw new InvalidDataException("Choose an exported JSON file smaller than 1 MB.");
            using var reader=new StreamReader(configuration.OpenReadStream());var json=await reader.ReadToEndAsync(token);
            var imports=ProjectConfigurationImport.Parse(json,validator);await CheckConflicts(imports,token);
            ViewBag.PreviewToken=Protector.Protect(JsonSerializer.Serialize(new PreviewEnvelope(Actor,DateTimeOffset.UtcNow.AddMinutes(15),json)));
            return View(imports);
        }
        catch(InvalidDataException ex) { ModelState.AddModelError("",ex.Message);return View("Index"); }
    }
    [HttpPost("/Projects/ImportConfiguration/Confirm"),RequestSizeLimit(4000000),RequestFormLimits(ValueLengthLimit=3000000)]
    public async Task<IActionResult> Confirm(string previewToken,bool provision,CancellationToken token)
    {
        try
        {
            if(string.IsNullOrEmpty(previewToken) || previewToken.Length>3000000) throw new InvalidDataException("Upload and preview the configuration first.");
            var envelope=JsonSerializer.Deserialize<PreviewEnvelope>(Protector.Unprotect(previewToken));
            if(envelope is null || envelope.Actor!=Actor || envelope.Expires<DateTimeOffset.UtcNow) throw new InvalidDataException("The preview expired. Upload the file again.");
            var imports=ProjectConfigurationImport.Parse(envelope.Json,validator);
            await using var transaction=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,token);
            await CheckConflicts(imports,token);
            foreach(var item in imports)
            {
                var project=item.Project;
                var username=$"ftp_{new string((project.RuntimeKey ?? project.Key).Where(char.IsAsciiLetterOrDigit).Take(12).ToArray())}_{project.Id.ToString("N")[..8]}";
                var password=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_');
                db.Projects.Add(project);
                if(item.Deployment is not null) db.DeploymentConfigurations.Add(item.Deployment);
                db.ProjectDomains.AddRange(item.Domains);
                db.DeploymentCredentials.AddRange(vault.Protect(project.Id,"ftp.username",username),vault.Protect(project.Id,"ftp.password",password));
                if(provision) db.ProvisioningJobs.Add(new(){ProjectId=project.Id});
                db.AuditLogs.Add(new(){ActorUserId=Actor,Action="Configuration.Imported",EntityType="DeploymentProject",EntityId=project.Id.ToString(),SafeDetails=provision?"Imported project configuration and queued provisioning.":"Imported configuration only; provisioning not requested."});
            }
            await db.SaveChangesAsync(token);await transaction.CommitAsync(token);
            TempData["Success"]=$"Imported {imports.Count} project(s). " + (provision?"Provisioning is queued.":"Configuration saved. Run setup from the project when ready.");
            return RedirectToAction("Index","Projects");
        }
        catch(InvalidDataException ex) { ModelState.AddModelError("",ex.Message); }
        catch(Exception ex) when(ex is CryptographicException or JsonException) { ModelState.AddModelError("","Invalid preview. Upload the configuration again."); }
        catch(InvalidOperationException) { ModelState.AddModelError("","Import could not complete. Check that the panel credential encryption key is configured."); }
        catch(DbUpdateException) { ModelState.AddModelError("","A project conflicts with current configuration. Nothing was imported; preview the file again."); }
        return View("Index");
    }
    private async Task CheckConflicts(List<ImportedProject> imports,CancellationToken token)=>ProjectConfigurationImport.ValidateConflicts(imports,
        await db.Projects.AsNoTracking().ToListAsync(token),await db.ProjectDomains.Select(x=>x.HostName).ToListAsync(token),await db.Components.Where(x=>x.Port.HasValue).Select(x=>x.Port!.Value).ToListAsync(token));
}

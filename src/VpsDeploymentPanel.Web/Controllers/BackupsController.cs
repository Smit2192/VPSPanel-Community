using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VpsDeploymentPanel.Web.Services;
namespace VpsDeploymentPanel.Web.Controllers;
[Authorize(Roles="Administrators"),AutoValidateAntiforgeryToken,ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class BackupsController(PanelBackupService backups,RestoreStaging staging,SnapshotService snapshots,SignInManager<IdentityUser> signIn) : Controller
{
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken token)
    {
        try { ViewBag.Snapshots=await snapshots.ListAsync(token); }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception) { ViewBag.SnapshotError=ex.Message; ViewBag.Snapshots=new List<SnapshotInfo>(); }
        return View();
    }
    [HttpPost,EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Export(string password,CancellationToken token)
    {
        try { return File(await backups.ExportAsync(password,token),"application/octet-stream",$"vps-panel-{DateTime.UtcNow:yyyyMMdd-HHmmss}.vpsbak"); }
        catch(InvalidDataException ex) { TempData["Error"]=ex.Message; return RedirectToAction(nameof(Index)); }
    }
    [HttpPost,RequestSizeLimit(135266304),RequestFormLimits(MultipartBodyLengthLimit=135266304),EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Preview(IFormFile? archive,string password,CancellationToken token)
    {
        try
        {
            if(archive is null || archive.Length<52 || archive.Length>BackupEncryption.MaxBytes) throw new InvalidDataException("Select a panel .vpsbak archive smaller than 128 MB.");
            using var buffer=new MemoryStream(); await archive.CopyToAsync(buffer,token);
            var bytes=buffer.ToArray(); var backup=backups.Read(bytes,password);
            var preview=await backups.ValidateAsync(backup,token);
            ViewBag.RestoreToken=staging.Add(Actor,bytes);
            return View(preview);
        }
        catch(InvalidDataException ex) { TempData["Error"]=ex.Message; return RedirectToAction(nameof(Index)); }
    }
    [HttpPost,EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Restore(string restoreToken,string password,string confirmation,CancellationToken token)
    {
        try
        {
            if(confirmation!="RESTORE") throw new InvalidDataException("Type RESTORE to confirm replacement of the panel database.");
            var backup=backups.Read(staging.Get(Actor,restoreToken),password);
            await backups.RestoreAsync(backup,Actor,token);
            staging.Remove(restoreToken); await signIn.SignOutAsync();
            TempData["Success"]="Panel database restored. Sign in with an administrator account from the backup. Review and enable email alerts when ready.";
            return Redirect("/Login");
        }
        catch(Exception ex) when(ex is InvalidDataException or JsonException or System.Security.Cryptography.CryptographicException or Microsoft.Data.SqlClient.SqlException or InvalidOperationException or FormatException or ArgumentException)
        {
            TempData["Error"]=ex is InvalidDataException ? ex.Message : "Restore could not be completed; database changes were rolled back. Check archive compatibility and the server database permissions.";
            return RedirectToAction(nameof(Index));
        }
    }
    [HttpPost,EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> CreateSnapshot(string password,bool acknowledge,CancellationToken token)
    {
        try { if(!acknowledge) throw new InvalidDataException("Acknowledge the live filesystem export limitations first."); await snapshots.CreateAsync(password,token); TempData["Success"]="VPS filesystem export requested. Refresh this page to check progress."; }
        catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException) { TempData["Error"]=ex.Message; }
        return RedirectToAction(nameof(Index));
    }
    [HttpPost]
    public async Task<IActionResult> DeleteSnapshot(string id,CancellationToken token)
    {
        try { await snapshots.DeleteAsync(id,token); TempData["Success"]="Export deleted from the server."; }
        catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException) { TempData["Error"]=ex.Message; }
        return RedirectToAction(nameof(Index));
    }
    [HttpGet]
    public async Task DownloadSnapshot(string id,CancellationToken token)
    {
        try { await snapshots.DownloadAsync(id,Response,token); }
        catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException or IOException)
        {
            if(Response.HasStarted) HttpContext.Abort();
            else { Response.StatusCode=409; Response.ContentLength=null; Response.Headers.Remove("Content-Disposition"); await Response.WriteAsync("Export is unavailable. Refresh the backup page and try again.",token); }
        }
    }
}

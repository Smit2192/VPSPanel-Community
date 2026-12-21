using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
namespace VpsDeploymentPanel.Web.Controllers;
[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken]
public sealed class NotificationsController(ApplicationDbContext db, DeploymentCredentialVault vault, IAlertEmailSender sender) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken token)
    {
        var s = await db.EmailAlertConfigurations.AsNoTracking().FirstOrDefaultAsync(token) ?? new();
        ViewBag.Status = s;
        return View(new EmailSettingsInput { Enabled=s.Enabled, Host=s.Host, Port=s.Port, UseStartTls=s.UseStartTls, Username=s.Username,
            FromAddress=s.FromAddress, Recipients=s.Recipients, CriticalOnly=s.CriticalOnly, SendRecovery=s.SendRecovery });
    }
    [HttpPost]
    public async Task<IActionResult> Save(EmailSettingsInput input, CancellationToken token)
    {
        try { SmtpAlertEmailSender.ParseRecipients(input.Recipients ?? ""); }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { ModelState.AddModelError(nameof(input.Recipients), "Enter 1?20 valid addresses, separated by commas."); }
        if (string.IsNullOrWhiteSpace(input.Host) || input.Host.Any(char.IsWhiteSpace) || input.Host.Contains('/') || input.Host.Contains(':')) ModelState.AddModelError(nameof(input.Host), "Enter an SMTP hostname without a scheme or port.");
        var s = await db.EmailAlertConfigurations.FirstOrDefaultAsync(token);
        if (!ModelState.IsValid)
        {
            input.Password = null; ModelState.Remove(nameof(input.Password)); ViewBag.Status = s ?? new(); return View("Index", input);
        }
        var newOrEnabling = s is null || (!s.Enabled && input.Enabled);
        if (s is null) { s = new(); db.EmailAlertConfigurations.Add(s); }
        s.Enabled=input.Enabled; s.Host=input.Host.Trim(); s.Port=input.Port; s.UseStartTls=input.UseStartTls; s.Username=input.Username;
        s.FromAddress=input.FromAddress; s.Recipients=string.Join(",", SmtpAlertEmailSender.ParseRecipients(input.Recipients ?? ""));
        s.CriticalOnly=input.CriticalOnly; s.SendRecovery=input.SendRecovery;
        if (input.ClearPassword) s.ProtectedPassword=null;
        else if (!string.IsNullOrEmpty(input.Password)) s.ProtectedPassword=JsonSerializer.Serialize(vault.Protect(Guid.Empty,"smtp.password",input.Password));
        if (newOrEnabling) s.LastProcessedEventId=await db.MonitoringAlertEvents.MaxAsync(x => (long?)x.Id,token) ?? 0;
        s.LastError=null;
        db.AuditLogs.Add(new() { Action="EmailSettingsUpdated", EntityType="EmailAlertConfiguration", ActorUserId=User.FindFirstValue(ClaimTypes.NameIdentifier), SafeDetails="SMTP settings updated." });
        await db.SaveChangesAsync(token);
        TempData["Success"]="Email alert settings saved. New alert events will use these settings.";
        return RedirectToAction(nameof(Index));
    }
    [HttpPost, Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Test(CancellationToken token)
    {
        var s=await db.EmailAlertConfigurations.FirstOrDefaultAsync(token);
        if (s is null) { TempData["Error"]="Save SMTP settings first."; return RedirectToAction(nameof(Index)); }
        s.LastAttemptAt=DateTimeOffset.UtcNow;
        try { await sender.SendAsync(s,"[VPS Panel] Test notification","Your VPS Panel email delivery is configured successfully.",token); s.LastSentAt=DateTimeOffset.UtcNow; s.LastError=null; TempData["Success"]="Test email accepted by the SMTP server."; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { s.LastError="Test delivery failed. Check SMTP host, port, STARTTLS, credentials and recipients."; TempData["Error"]=s.LastError; }
        await db.SaveChangesAsync(token);
        return RedirectToAction(nameof(Index));
    }
}

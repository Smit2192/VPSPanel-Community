using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
namespace VpsDeploymentPanel.Web.Services;

public interface IAlertEmailSender
{
    Task SendAsync(EmailAlertConfiguration settings, string subject, string body, CancellationToken token);
}
public sealed class SmtpAlertEmailSender(DeploymentCredentialVault vault) : IAlertEmailSender
{
    public static string[] ParseRecipients(string recipients)
    {
        var result = recipients.Split([';', ',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => new MailAddress(x).Address).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (result.Length is < 1 or > 20) throw new FormatException("Enter between 1 and 20 recipient email addresses.");
        return result;
    }
    public async Task SendAsync(EmailAlertConfiguration settings, string subject, string body, CancellationToken token)
    {
        using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.UseStartTls, UseDefaultCredentials = false };
        if (!string.IsNullOrWhiteSpace(settings.Username))
        {
            var password = settings.ProtectedPassword is null ? "" : vault.Reveal(JsonSerializer.Deserialize<DeploymentCredential>(settings.ProtectedPassword)!);
            client.Credentials = new NetworkCredential(settings.Username, password);
        }
        using var message = new MailMessage { From = new MailAddress(settings.FromAddress), Subject = subject, Body = body, IsBodyHtml = false };
        foreach (var recipient in ParseRecipients(settings.Recipients)) message.To.Add(recipient);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await client.SendMailAsync(message, timeout.Token);
    }
}
public sealed class EmailAlertDispatcher(ApplicationDbContext db, IAlertEmailSender sender)
{
    public static bool ShouldSend(EmailAlertConfiguration settings, MonitoringAlertEvent item) =>
        item.EventType is "Created" or "Escalated" || (settings.SendRecovery && item.EventType == "Recovered");

    public async Task DispatchAsync(CancellationToken token)
    {
        var settings = await db.EmailAlertConfigurations.FirstOrDefaultAsync(token);
        if (settings is null || !settings.Enabled) return;
        if (settings.LastError is not null && settings.LastAttemptAt > DateTimeOffset.UtcNow.AddMinutes(-5)) return;
        var events = await db.MonitoringAlertEvents.Include(x => x.Alert).Where(x => x.Id > settings.LastProcessedEventId)
            .OrderBy(x => x.Id).Take(50).ToListAsync(token);
        foreach (var item in events)
        {
            if (ShouldSend(settings, item) && (!settings.CriticalOnly || item.Alert.Severity == "Critical"))
            {
                settings.LastAttemptAt = DateTimeOffset.UtcNow;
                try
                {
                    await sender.SendAsync(settings, $"[VPS Panel] {item.Alert.Severity}: {item.EventType} ? {item.Alert.Category}",
                        $"{item.Alert.Summary}\n\nEvent: {item.EventType}\nTime (UTC): {item.OccurredAt:u}\nAlert: {item.AlertId}\n{item.Details}", token);
                    settings.LastSentAt = DateTimeOffset.UtcNow;
                    settings.LastError = null;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    settings.LastError = "Email delivery failed. Check SMTP host, port, TLS, credentials and recipient permissions. Retrying in 5 minutes.";
                    await db.SaveChangesAsync(token);
                    return;
                }
            }
            settings.LastProcessedEventId = item.Id;
            await db.SaveChangesAsync(token);
        }
    }
}

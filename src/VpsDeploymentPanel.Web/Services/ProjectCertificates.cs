using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public static class ProjectCertificates
{
    public static async Task UpdateAsync(ApplicationDbContext db, Guid projectId, IEnumerable<ProjectDomain> domains,
        IReadOnlyList<DomainCertificateStatus> statuses, CancellationToken token, string? renewalHost = null, bool preserveErrors = false)
    {
        if (statuses.Count == 0) return;
        var records = await db.SslCertificates.Where(x => x.ProjectId == projectId).ToDictionaryAsync(x => x.ProjectDomainId, token);
        var byHost = statuses.ToDictionary(x => x.HostName, StringComparer.Ordinal);
        foreach (var domain in domains)
        {
            if (!byHost.TryGetValue(domain.HostName, out var status)) continue;
            if (!records.TryGetValue(domain.Id, out var record))
            {
                record = new SslCertificateRecord { ProjectId = projectId, ProjectDomainId = domain.Id, Status = status.Status };
                db.SslCertificates.Add(record);
            }
            // Polling checks certificate files without rechecking DNS.
            if (!preserveErrors || status.Status != "Pending SSL" || record.Status != "Pending DNS")
                record.Status = status.Status;
            record.ExpiresAt = status.ExpiresAt;
            if (!preserveErrors || record.Status == "Active" && record.LastRenewalAttemptAt is null)
                record.LastSafeError = status.SafeError ?? (status.Status.StartsWith("Pending", StringComparison.Ordinal) ? record.LastSafeError : null);
            if (status.HostName == renewalHost) record.LastRenewalAttemptAt = DateTimeOffset.UtcNow;
            if (status.Status == "Active") record.IssuedAt ??= DateTimeOffset.UtcNow;
            else if (status.ExpiresAt is null) record.IssuedAt = null;
        }
    }
}

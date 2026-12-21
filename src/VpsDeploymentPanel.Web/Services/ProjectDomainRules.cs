using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public static partial class ProjectDomainRules
{
    [GeneratedRegex(@"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9](?:[a-z0-9-]{0,57}[a-z0-9])?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    public static string? Normalize(string? value)
    {
        var input = value?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(input)) return null;
        var wildcard = input.StartsWith("*.", StringComparison.Ordinal);
        try
        {
            var host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(wildcard ? input[2..] : input).ToLowerInvariant();
            if (!HostPattern().IsMatch(host)) return null;
            var normalized = wildcard ? "*." + host : host;
            return normalized.Length <= 253 ? normalized : null;
        }
        catch (ArgumentException) { return null; }
    }

    public static bool Overlaps(string first, string second) =>
        first.Equals(second, StringComparison.OrdinalIgnoreCase) ||
        CoversSuffix(first, second) || CoversSuffix(second, first);

    private static bool CoversSuffix(string host, string other) =>
        host.StartsWith("*.", StringComparison.Ordinal) && other.EndsWith(host[1..], StringComparison.OrdinalIgnoreCase);

    public static bool MatchesWildcard(string wildcard, string host) =>
        CoversSuffix(wildcard, host) && host.IndexOf('.') == host.Length - wildcard.Length + 1;

    public static async Task<bool> IsAssignedElsewhereAsync(ApplicationDbContext db, Guid? projectId, IEnumerable<string> hosts, CancellationToken token)
    {
        var requested = hosts.ToArray();
        var existing = await db.ProjectDomains.Where(x => x.ProjectId != projectId).Select(x => x.HostName)
            .Concat(db.Projects.Where(x => x.Id != projectId).Select(x => x.Domain))
            .Concat(db.Projects.Where(x => x.Id != projectId && x.ApiSubdomain != null).Select(x => x.ApiSubdomain!))
            .Distinct().ToListAsync(token);
        return existing.Any(assigned => requested.Any(host => Overlaps(assigned, host)));
    }

    public static ProjectDomainRequest ToRequest(ProjectDomain domain) =>
        new(domain.HostName, domain.IsPrimary, domain.SslEnabled, domain.RedirectToPrimary, domain.RedirectHttpToHttps && domain.SslEnabled);
}

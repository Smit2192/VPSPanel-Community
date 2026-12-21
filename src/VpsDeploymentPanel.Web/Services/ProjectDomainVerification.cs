using System.Net;
using System.Net.Sockets;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public static class ProjectDomainVerification
{
    public static async Task<string> CheckAsync(ProjectDomain domain, ProjectDomain primary, bool httpsActive,
        bool primaryUsesHttps, bool verifyRequestedHttps, string host, Uri? healthUrl, CancellationToken token)
    {
        domain.LastHealthCheckAt = DateTimeOffset.UtcNow;
        domain.DnsVerifiedAt = null;
        domain.LastHttpStatusCode = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, deadline.Token);
            if (addresses.Length == 0 || addresses.Any(address => !MonitoringBackgroundService.IsPublicAddress(address)))
                return Failure(domain, "Pending DNS", "DNS must resolve exclusively to public addresses.");
            domain.DnsVerifiedAt = DateTimeOffset.UtcNow;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is (SocketException or OperationCanceledException))
        {
            return Failure(domain, "Pending DNS", "DNS lookup failed. Check the public A and AAAA records.");
        }

        using var client = MonitoringBackgroundService.CreateHealthClient();
        try
        {
            var expectedHost = domain.RedirectToPrimary ? primary.HostName : host;
            var expectedScheme = domain.RedirectToPrimary ? (primaryUsesHttps ? "https" : "http") : "https";
            var expectHttpRedirect = domain.RedirectToPrimary || (httpsActive && domain.RedirectHttpToHttps);
            var http = await ProbeAsync(client, "http", host, healthUrl, expectHttpRedirect, expectedScheme, expectedHost, deadline.Token);
            domain.LastHttpStatusCode = http.Code;
            if (!http.Accepted) return Failure(domain, "Unhealthy", $"HTTP returned {http.Code} with an unexpected response or redirect.");
            var checkHttps = httpsActive || verifyRequestedHttps && domain.SslEnabled;
            if (checkHttps)
            {
                var https = await ProbeAsync(client, "https", host, healthUrl, domain.RedirectToPrimary, expectedScheme, expectedHost, deadline.Token);
                domain.LastHttpStatusCode = https.Code;
                if (!https.Accepted) return Failure(domain, "Unhealthy", $"HTTPS returned {https.Code} with an unexpected response or redirect.");
            }
            domain.HealthStatus = checkHttps || !domain.SslEnabled ? "Healthy" : "HTTP healthy";
            return checkHttps ? "DNS, HTTP and HTTPS checks passed." : "DNS and HTTP checks passed.";
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is (HttpRequestException or OperationCanceledException))
        {
            return Failure(domain, "Unhealthy", "The web endpoint could not be reached or its HTTPS certificate could not be verified.");
        }
    }

    private static async Task<(int Code, bool Accepted)> ProbeAsync(HttpClient client, string scheme, string host,
        Uri? healthUrl, bool expectRedirect, string targetScheme, string targetHost, CancellationToken token)
    {
        var url = new UriBuilder(scheme, host) { Path = healthUrl?.AbsolutePath ?? "/", Query = healthUrl?.Query ?? "" }.Uri;
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        var code = (int)response.StatusCode;
        var redirect = code is >= 300 and < 400 && response.Headers.Location is not null;
        if (!expectRedirect) return (code, response.IsSuccessStatusCode || redirect);
        return (code, redirect && Uri.TryCreate(url, response.Headers.Location, out var target) &&
            target.Scheme == targetScheme && target.Host == targetHost && target.IsDefaultPort &&
            target.PathAndQuery == url.PathAndQuery);
    }

    private static string Failure(ProjectDomain domain, string status, string message)
    {
        domain.HealthStatus = status;
        return message;
    }
}

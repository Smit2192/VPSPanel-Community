using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed partial class GitHubClient
{
    // Fetch a commit-pinned source archive without exposing the user token to build tools.
    // The caller owns extraction and must reject links, traversal, and oversized output.
    public async Task DownloadSourceArchive(DeploymentProject project, string commitSha, string destination,
        string token, CancellationToken ct, long maxBytes = 256L * 1024 * 1024)
    {
        if (!Regex.IsMatch(commitSha, "\\A[0-9a-fA-F]{40}\\z"))
            throw new GitHubException("A full Git commit SHA is required for the server build.");
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        var path = RepositoryPath(RepositoryName(project.RepositoryUrl));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/{path}/zipball/{commitSha}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("VpsDeploymentPanel/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var redirect = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var location = redirect.Headers.Location;
        if (redirect.StatusCode != HttpStatusCode.Found || location is not { IsAbsoluteUri: true, Scheme: "https", Port: 443 }
            || location.Host != "codeload.github.com" || location.UserInfo.Length != 0)
            throw new GitHubException("GitHub did not return an approved source archive location.");
        // The short-lived archive URL is requested without an Authorization header.
        using var response = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, location),
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
            throw new GitHubException("The source archive could not be downloaded within the size limit.");
        var created = false;
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            var buffer = new byte[65536];
            long total = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, timeout.Token)) != 0)
            {
                total += count;
                if (total > maxBytes) throw new GitHubException("The source archive exceeds its size limit.");
                await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            }
            if (total == 0) throw new GitHubException("GitHub returned an empty source archive.");
        }
        catch
        {
            if (created && File.Exists(destination)) File.Delete(destination);
            throw;
        }
    }
}

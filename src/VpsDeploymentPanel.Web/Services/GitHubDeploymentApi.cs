using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed partial class GitHubClient
{
    public static string WorkflowName(DeploymentProject project) => "vps-panel-" + project.Id.ToString("N") + ".yml";
    public static string RepositoryName(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com" || uri.UserInfo.Length > 0 || uri.Query.Length > 0)
            throw new GitHubException("Select a valid GitHub repository.");
        var repository = uri.AbsolutePath.Trim('/');
        if (repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repository = repository[..^4];
        RepositoryPath(repository);
        return repository;
    }
    private async Task WriteApi(HttpMethod method, string path, object body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, "https://api.github.com/" + path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("VpsDeploymentPanel/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            string? githubMessage = null;
            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                try
                {
                    using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    var message = payload.RootElement.GetProperty("message").GetString();
                    if (message is { Length: > 0 and <= 240 } && !message.Any(char.IsControl)) githubMessage = message;
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
            }
            throw new GitHubException((int)response.StatusCode switch
        {
            401 => "GitHub authorization expired. Reconnect GitHub.",
            403 or 404 => "GitHub could not accept the build setup. Approve Contents, Workflows and Actions read/write permissions for the App installation, check repository write access, and reconnect GitHub.",
            409 => "The repository changed during setup. Retry deployment.",
            422 => "GitHub rejected the workflow or branch update. " + (githubMessage is null ? "Check branch protection and workflow availability on the default branch." : "GitHub says: " + githubMessage),
            _ => "GitHub could not start the build. Try again later."
        });
        }
    }
    public async Task<string> InstallBuildWorkflow(DeploymentProject project, string yaml, string token, CancellationToken ct)
    {
        var path = RepositoryPath(RepositoryName(project.RepositoryUrl));
        using var repository = await Get(path, token, ct);
        var defaultBranch = repository.RootElement.GetProperty("default_branch").GetString()!;
        foreach (var branch in new[] { defaultBranch, project.Branch }.Distinct(StringComparer.Ordinal))
        {
            var workflow = ".github/workflows/" + WorkflowName(project);
            string? sha = null;
            try
            {
                using var existing = await Get($"{path}/contents/{workflow}?ref={Uri.EscapeDataString(branch)}", token, ct);
                var current = Encoding.UTF8.GetString(Convert.FromBase64String(existing.RootElement.GetProperty("content").GetString()!));
                if (!current.StartsWith("# Managed by VPS Panel project " + project.Id.ToString("D") + "\n", StringComparison.Ordinal))
                    throw new GitHubException("A workflow with this filename already exists and is not owned by this project. It was not overwritten.");
                if (current == yaml) continue;
                sha = existing.RootElement.GetProperty("sha").GetString();
            }
            catch (GitHubException ex) when (ex.Message.StartsWith("The repository or branch is unavailable", StringComparison.Ordinal))
            {
                // Verify the branch exists: a missing workflow is normal, a missing branch is not.
                using var branchCheck = await Get($"{path}/branches/{Uri.EscapeDataString(branch)}", token, ct);
            }
            var body = new Dictionary<string, object?> { ["message"] = "Configure VPS Panel build for " + project.Name,
                ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(yaml)), ["branch"] = branch };
            if (sha is not null) body["sha"] = sha;
            await WriteApi(HttpMethod.Put, $"{path}/contents/{workflow}", body, token, ct);
        }
        using var head = await Get($"{path}/branches/{Uri.EscapeDataString(project.Branch)}", token, ct);
        return head.RootElement.GetProperty("commit").GetProperty("sha").GetString()!;
    }
    public Task DispatchBuild(DeploymentProject project, string requestId, string token, CancellationToken ct) => WriteApi(HttpMethod.Post,
        RepositoryPath(RepositoryName(project.RepositoryUrl)) + "/actions/workflows/" + WorkflowName(project) + "/dispatches",
        new { @ref = project.Branch, inputs = new { panel_request_id = requestId } }, token, ct);

    public async Task<JsonElement?> FindBuild(DeploymentProject project, string requestId, string token, CancellationToken ct)
    {
        var path = RepositoryPath(RepositoryName(project.RepositoryUrl));
        using var runs = await Get($"{path}/actions/workflows/{WorkflowName(project)}/runs?event=workflow_dispatch&branch={Uri.EscapeDataString(project.Branch)}&per_page=100", token, ct);
        foreach (var run in runs.RootElement.GetProperty("workflow_runs").EnumerateArray())
            if (run.GetProperty("display_title").GetString() == "VPS Panel " + requestId) return run.Clone();
        return null;
    }
    public async Task<string> BranchHead(DeploymentProject project, string token, CancellationToken ct)
    {
        using var branch = await Get(RepositoryPath(RepositoryName(project.RepositoryUrl)) + "/branches/" + Uri.EscapeDataString(project.Branch), token, ct);
        return branch.RootElement.GetProperty("commit").GetProperty("sha").GetString()!;
    }

    public async Task<JsonElement> BuildJobs(DeploymentProject project, long runId, string token, CancellationToken ct)
    {
        using var jobs = await Get(RepositoryPath(RepositoryName(project.RepositoryUrl)) + $"/actions/runs/{runId}/jobs?per_page=100", token, ct);
        return jobs.RootElement.GetProperty("jobs").Clone();
    }

    public async Task<string> JobLog(DeploymentProject project, long jobId, string token, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        ct = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/" + RepositoryPath(RepositoryName(project.RepositoryUrl)) + $"/actions/jobs/{jobId}/logs");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("VpsDeploymentPanel/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var location = response.Headers.Location;
        if (response.StatusCode != HttpStatusCode.Found || !ApprovedStorageLocation(location))
            return "Job logs are not available yet. Wait for the job to complete or open GitHub Actions.";
        // Signed URLs and credentials never reach the browser or request loggers.
        using var logResponse = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, location), HttpCompletionOption.ResponseHeadersRead, ct);
        if (!logResponse.IsSuccessStatusCode) return "GitHub job logs could not be downloaded.";
        await using var stream = await logResponse.Content.ReadAsStreamAsync(ct);
        const int limit = 512 * 1024;
        var bytes = new byte[limit + 1];
        var length = 0;
        while (length < bytes.Length)
        {
            var read = await stream.ReadAsync(bytes.AsMemory(length), ct);
            if (read == 0) break;
            length += read;
        }
        var text = Encoding.UTF8.GetString(bytes, 0, Math.Min(length, limit));
        return text + (length > limit ? "\n[Log truncated at 512 KiB. Open GitHub for the full log.]" : "");
    }

    internal static bool ApprovedStorageLocation(Uri? location) => location is { IsAbsoluteUri: true, Scheme: "https", Port: 443 }
        && location.UserInfo.Length == 0 && (location.Host.EndsWith(".blob.core.windows.net", StringComparison.OrdinalIgnoreCase)
            || location.Host.EndsWith(".actions.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    public async Task DownloadBuild(DeploymentProject project, long runId, string artifactPath, string token, CancellationToken ct,
        int maxArtifactMiB = ArtifactSizeLimits.DefaultMiB)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        ct = timeout.Token;
        if (maxArtifactMiB is < ArtifactSizeLimits.MinimumMiB or > ArtifactSizeLimits.MaximumMiB)
            throw new ArgumentOutOfRangeException(nameof(maxArtifactMiB));
        var maxSize = (long)maxArtifactMiB * 1024 * 1024;
        var path = RepositoryPath(RepositoryName(project.RepositoryUrl));
        using var artifacts = await Get($"{path}/actions/runs/{runId}/artifacts?per_page=100", token, ct);
        var matches = artifacts.RootElement.GetProperty("artifacts").EnumerateArray()
            .Where(item => item.GetProperty("name").GetString() == "panel-" + project.Id.ToString("N") && !item.GetProperty("expired").GetBoolean()).ToArray();
        if (matches.Length != 1 || matches[0].GetProperty("size_in_bytes").GetInt64() > maxSize)
            throw new GitHubException($"Build artifact is missing, ambiguous, expired or exceeds the {maxArtifactMiB} MiB limit.");
        var id = matches[0].GetProperty("id").GetInt64();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/{path}/actions/artifacts/{id}/zip");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("VpsDeploymentPanel/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        using var redirect = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var location = redirect.Headers.Location;
        if (redirect.StatusCode != HttpStatusCode.Found || location is null || !location.IsAbsoluteUri || location.Scheme != "https" || location.UserInfo.Length > 0
            || !(location.Host.EndsWith(".blob.core.windows.net", StringComparison.OrdinalIgnoreCase) || location.Host.EndsWith(".actions.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            throw new GitHubException("GitHub did not return an approved artifact download location.");
        // No Authorization header is sent to the temporary storage URL.
        using var download = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, location), HttpCompletionOption.ResponseHeadersRead, ct);
        if (!download.IsSuccessStatusCode || download.Content.Headers.ContentLength > maxSize) throw new GitHubException("The build artifact could not be downloaded within the size limit.");
        await using var source = await download.Content.ReadAsStreamAsync(ct);
        await using var destination = new FileStream(artifactPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[65536];
        long size = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            size += read;
            if (size > maxSize) throw new GitHubException($"Build artifact exceeds the {maxArtifactMiB} MiB download limit.");
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}

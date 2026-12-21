using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;

namespace VpsDeploymentPanel.Web.Services;

public sealed class GitHubOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string AppSlug { get; set; } = "";
    public string CallbackUrl { get; set; } = "";
    public bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret)
        && Regex.IsMatch(AppSlug, "^[A-Za-z0-9-]+$") && Uri.TryCreate(CallbackUrl, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.AbsolutePath == "/GitHub/Callback" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;
}

public sealed class GitHubException(string message) : Exception(message);
public sealed record GitHubToken(string AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt, DateTimeOffset? RefreshExpiresAt, string Login);
public sealed record GitHubInstallation(long Id, string Account, bool CanDeploy = false, bool CanRead = false);
public sealed record GitHubRepository(long Id, string FullName, string DefaultBranch, bool Private);

public sealed class GitHubConnectionStore(ApplicationDbContext db, IDataProtectionProvider protection)
{
    private IDataProtector Protector(string userId) => protection.CreateProtector("GitHub.Connection.v1", userId);
    public async Task<GitHubToken?> Read(string userId, CancellationToken ct)
    {
        var row = await db.UserTokens.AsNoTracking().SingleOrDefaultAsync(row => row.UserId == userId && row.LoginProvider == "PanelGitHub" && row.Name == "Connection", ct);
        if (row?.Value is null) return null;
        try { return JsonSerializer.Deserialize<GitHubToken>(Protector(userId).Unprotect(row.Value)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw new GitHubException("The saved GitHub connection cannot be read. Disconnect and reconnect GitHub."); }
    }
    public async Task Write(string userId, GitHubToken token, CancellationToken ct)
    {
        var row = await db.UserTokens.SingleOrDefaultAsync(row => row.UserId == userId && row.LoginProvider == "PanelGitHub" && row.Name == "Connection", ct);
        if (row is null) { row = new IdentityUserToken<string> { UserId = userId, LoginProvider = "PanelGitHub", Name = "Connection" }; db.UserTokens.Add(row); }
        row.Value = Protector(userId).Protect(JsonSerializer.Serialize(token));
        await db.SaveChangesAsync(ct);
    }
    public async Task Remove(string userId, CancellationToken ct)
    {
        await db.UserTokens.Where(row => row.UserId == userId && row.LoginProvider == "PanelGitHub" && row.Name == "Connection").ExecuteDeleteAsync(ct);
    }
}

public sealed partial class GitHubClient(HttpClient http, IConfiguration configuration)
{
    public GitHubOptions Options => configuration.GetSection("GitHub").Get<GitHubOptions>() ?? new();

    public async Task<GitHubToken> Exchange(string code, string verifier, CancellationToken ct)
    {
        var token = await Token(new() { ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = Options.CallbackUrl }, "", ct);
        using var user = await Get("user", token.AccessToken, ct);
        return token with { Login = user.RootElement.GetProperty("login").GetString() ?? "GitHub user" };
    }
    public Task<GitHubToken> Refresh(GitHubToken token, CancellationToken ct) => Token(new()
        { ["grant_type"] = "refresh_token", ["refresh_token"] = token.RefreshToken! }, token.Login, ct);

    private async Task<GitHubToken> Token(Dictionary<string, string> fields, string login, CancellationToken ct)
    {
        if (!Options.Configured) throw new GitHubException("GitHub App setup is incomplete. Ask the server administrator to configure it.");
        fields["client_id"] = Options.ClientId;
        fields["client_secret"] = Options.ClientSecret;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token") { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.Add(new("application/json"));
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new GitHubException("GitHub authorization failed. Reconnect GitHub and try again.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if (!root.TryGetProperty("access_token", out var access) || string.IsNullOrEmpty(access.GetString()))
            throw new GitHubException("GitHub did not grant access. Check the App configuration and reconnect.");
        var now = DateTimeOffset.UtcNow;
        return new(access.GetString()!, root.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null,
            root.TryGetProperty("expires_in", out var expires) ? now.AddSeconds(expires.GetInt32()) : null,
            root.TryGetProperty("refresh_token_expires_in", out var refreshExpires) ? now.AddSeconds(refreshExpires.GetInt32()) : null, login);
    }

    public async Task<JsonDocument> Get(string path, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        request.Headers.UserAgent.ParseAdd("VpsDeploymentPanel/1.0");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new GitHubException((int)response.StatusCode switch
        {
            401 => "GitHub access expired or was revoked. Reconnect GitHub.",
            403 or 429 => "GitHub denied this request or its rate limit was reached. Check App permissions or try again later.",
            404 => "The repository or branch is unavailable. Check the App installation and repository access.",
            409 => "This repository is empty. Push your application code before selecting a branch.",
            _ => "GitHub could not complete the request. Try again later."
        });
        try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)); }
        catch (JsonException) { throw new GitHubException("GitHub returned an unexpected response. Try again."); }
    }

    public async Task<List<GitHubInstallation>> Installations(string token, CancellationToken ct)
    {
        var result = new List<GitHubInstallation>();
        for (var page = 1; page <= 20; page++)
        {
            using var json = await Get($"user/installations?per_page=100&page={page}", token, ct);
            var rows = json.RootElement.GetProperty("installations").EnumerateArray().ToArray();
            result.AddRange(rows.Where(row => !row.TryGetProperty("suspended_at", out var suspended) || suspended.ValueKind == JsonValueKind.Null)
                .Select(row => new GitHubInstallation(row.GetProperty("id").GetInt64(), row.GetProperty("account").GetProperty("login").GetString()!,
                    row.TryGetProperty("permissions", out var permissions) && new[] { "contents", "workflows", "actions" }
                        .All(name => permissions.TryGetProperty(name, out var permission) && permission.GetString() == "write"),
                    row.TryGetProperty("permissions", out var readable) && readable.TryGetProperty("contents", out var contents)
                        && contents.GetString() is "read" or "write")));
            if (rows.Length < 100) return result;
        }
        throw new GitHubException("Too many GitHub installations to list. Narrow the App's account access.");
    }
    public async Task<List<GitHubRepository>> Repositories(long installationId, string token, CancellationToken ct)
    {
        if (installationId <= 0) throw new GitHubException("Select a GitHub account first.");
        var result = new List<GitHubRepository>();
        for (var page = 1; page <= 20; page++)
        {
            using var json = await Get($"user/installations/{installationId}/repositories?per_page=100&page={page}", token, ct);
            var rows = json.RootElement.GetProperty("repositories").EnumerateArray().ToArray();
            result.AddRange(rows.Select(row => new GitHubRepository(row.GetProperty("id").GetInt64(), row.GetProperty("full_name").GetString()!,
                row.GetProperty("default_branch").GetString() ?? "main", row.GetProperty("private").GetBoolean())));
            if (rows.Length < 100) return result.OrderBy(repo => repo.FullName).ToList();
        }
        throw new GitHubException("More than 2,000 repositories are available. Limit the App installation to the repositories you need.");
    }
    public static string RepositoryPath(string repository)
    {
        if (repository.Length > 200 || !Regex.IsMatch(repository, @"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9_.-]+$") || repository.Split('/').Any(part => part is "." or ".."))
            throw new GitHubException("Select a valid GitHub repository.");
        return "repos/" + repository;
    }
    public async Task<List<string>> Branches(string repository, string token, CancellationToken ct)
    {
        var path = RepositoryPath(repository);
        var result = new List<string>();
        for (var page = 1; page <= 20; page++)
        {
            using var json = await Get($"{path}/branches?per_page=100&page={page}", token, ct);
            var rows = json.RootElement.EnumerateArray().ToArray();
            result.AddRange(rows.Select(row => row.GetProperty("name").GetString()!));
            if (rows.Length < 100) return result;
        }
        throw new GitHubException("More than 2,000 branches are available. Enter the branch manually.");
    }
    public async Task<List<DetectedApplication>> Detect(string repository, string branch, string token, CancellationToken ct, bool dockerOnly = false)
    {
        var path = RepositoryPath(repository);
        if (string.IsNullOrWhiteSpace(branch) || branch.Length > 100) throw new GitHubException("Select a branch first.");
        using var head = await Get($"{path}/branches/{Uri.EscapeDataString(branch)}", token, ct);
        var sha = head.RootElement.GetProperty("commit").GetProperty("sha").GetString()!;
        using var tree = await Get($"{path}/git/trees/{Uri.EscapeDataString(sha)}?recursive=1", token, ct);
        if (tree.RootElement.GetProperty("truncated").GetBoolean())
            throw new GitHubException("This repository is too large for a complete scan. Configure its source paths manually.");
        var files = tree.RootElement.GetProperty("tree").EnumerateArray().Where(row => row.GetProperty("type").GetString() == "blob" && row.GetProperty("mode").GetString() != "120000")
            .Select(row => (Path: row.GetProperty("path").GetString()!, Sha: row.GetProperty("sha").GetString()!)).ToArray();
        var manifests = files.Where(file => dockerOnly ? RepositoryDetection.IsDockerfile(file.Path)
            : RepositoryDetection.IsManifest(file.Path)).Take(21).ToArray();
        if (manifests.Length > 20) throw new GitHubException("More than 20 application manifests were found. Configure this monorepo manually.");
        var content = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in manifests)
        {
            using var blob = await Get($"{path}/git/blobs/{Uri.EscapeDataString(file.Sha)}", token, ct);
            if (blob.RootElement.GetProperty("size").GetInt64() > 131072) continue;
            try { content[file.Path] = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(blob.RootElement.GetProperty("content").GetString() ?? "")); }
            catch (FormatException) { throw new GitHubException("An application manifest could not be read. Configure its paths manually."); }
        }
        return RepositoryDetection.Detect(content, files.Select(file => file.Path), dockerOnly);
    }
}

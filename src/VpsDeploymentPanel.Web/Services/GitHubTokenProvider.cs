namespace VpsDeploymentPanel.Web.Services;

public sealed class GitHubTokenProvider(GitHubClient github, GitHubConnectionStore store)
{
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    public async Task<string> Get(string userId, CancellationToken ct)
    {
        if (!github.Options.Configured) throw new GitHubException("GitHub App setup is incomplete.");
        var token = await store.Read(userId, ct) ?? throw new GitHubException("Connect your GitHub account first.");
        if (token.ExpiresAt is null || token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return token.AccessToken;
        await RefreshLock.WaitAsync(ct);
        try
        {
            token = await store.Read(userId, ct) ?? throw new GitHubException("Connect your GitHub account first.");
            if (token.ExpiresAt is null || token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return token.AccessToken;
            if (token.RefreshToken is null || token.RefreshExpiresAt <= DateTimeOffset.UtcNow) throw new GitHubException("GitHub authorization expired. Reconnect your account.");
            token = await github.Refresh(token, ct);
            await store.Write(userId, token, ct);
            return token.AccessToken;
        }
        finally { RefreshLock.Release(); }
    }
}

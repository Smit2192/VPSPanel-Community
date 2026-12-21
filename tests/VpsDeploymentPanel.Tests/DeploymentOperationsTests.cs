using System.Net;
using Microsoft.Extensions.Configuration;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class DeploymentOperationsTests
{
    private static DeploymentProject Project() => new() { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = "https://github.com/owner/repo", Branch = "release/test" };

    [Fact]
    public void AutomaticDeploymentRequiresNewCommitIdleQueueAndApprovedSource()
    {
        var project = Project();
        var settings = new AutoDeploySettings("admin", project.RepositoryUrl, project.Branch, "old");
        Assert.True(ProjectDeploymentSettings.ShouldQueue(settings, project, "new", false, false));
        Assert.False(ProjectDeploymentSettings.ShouldQueue(settings, project, "old", false, false));
        Assert.False(ProjectDeploymentSettings.ShouldQueue(settings, project, "new", true, false));
        Assert.False(ProjectDeploymentSettings.ShouldQueue(settings, project, "new", false, true));
        Assert.False(ProjectDeploymentSettings.ShouldQueue(settings with { Branch = "main" }, project, "new", false, false));
        Assert.False(ProjectDeploymentSettings.ShouldQueue(settings with { RepositoryUrl = "https://github.com/other/repo" }, project, "new", false, false));
    }

    [Fact]
    public void RequiredNamesAreValidatedAndMissingValuesDoNotExposeSecrets()
    {
        Assert.Equal(new[] { "API_KEY", "DATABASE_URL" }, ProjectDeploymentSettings.ParseNames("API_KEY, DATABASE_URL\nAPI_KEY"));
        Assert.Throws<ArgumentException>(() => ProjectDeploymentSettings.ParseNames("API_KEY, BAD-KEY"));
        Assert.Throws<ArgumentException>(() => ProjectDeploymentSettings.ParseNames("1INVALID"));
        var missing = ProjectDeploymentSettings.MissingVariables(["API_KEY", "DATABASE_URL", "EMPTY"], new Dictionary<string, string> { ["API_KEY"] = "private-value", ["EMPTY"] = "  " });
        Assert.Equal(new[] { "DATABASE_URL", "EMPTY" }, missing);
        Assert.DoesNotContain("private-value", string.Join(",", missing));
    }

    [Fact]
    public void LogsMaskOverlappingSecretsTokensAndTerminalEscapes()
    {
        var result = DeploymentLogRedactor.Redact("\u001b[31msecret-long secret ghp_ABCD123 github_pat_abcdef\u001b[0m", ["secret", "secret-long"]);
        Assert.DoesNotContain("secret", result);
        Assert.DoesNotContain("ghp_", result);
        Assert.DoesNotContain("github_pat_", result);
        Assert.DoesNotContain("\u001b", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://127.0.0.1/internal")]
    [InlineData("https://evil.test/log")]
    [InlineData("https://trusted.blob.core.windows.net.evil.test/log")]
    [InlineData("https://trusted.blob.core.windows.net:8443/log")]
    [InlineData("https://user@trusted.blob.core.windows.net/log")]
    public async Task JobLogRejectsUnapprovedRedirectWithoutFollowingIt(string target)
    {
        var calls = 0;
        var github = new GitHubClient(new HttpClient(new Handler(request =>
        {
            calls++;
            return new(HttpStatusCode.Found) { Headers = { Location = new Uri(target) } };
        })), new ConfigurationBuilder().Build());
        Assert.Contains("not available", await github.JobLog(Project(), 1, "sensitive-token", default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task JobLogDownloadDoesNotForwardAuthorizationAndBoundsOutput()
    {
        var calls = 0;
        var github = new GitHubClient(new HttpClient(new Handler(request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Equal("sensitive-token", request.Headers.Authorization?.Parameter);
                return new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://logs.blob.core.windows.net/log?sig=private") } };
            }
            Assert.Null(request.Headers.Authorization);
            return new(HttpStatusCode.OK) { Content = new StringContent(new string('a', 600000)) };
        })), new ConfigurationBuilder().Build());
        var log = await github.JobLog(Project(), 1, "sensitive-token", default);
        Assert.Contains("truncated", log);
        Assert.True(log.Length < 525000);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task BranchLookupEscapesBranchSlashAndPreservesExactSha()
    {
        var github = new GitHubClient(new HttpClient(new Handler(request =>
        {
            Assert.EndsWith("/branches/release%2Ftest", request.RequestUri!.OriginalString);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"commit\":{\"sha\":\"exact-sha\"}}") };
        })), new ConfigurationBuilder().Build());
        Assert.Equal("exact-sha", await github.BranchHead(Project(), "token", default));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(reply(request));
    }
}

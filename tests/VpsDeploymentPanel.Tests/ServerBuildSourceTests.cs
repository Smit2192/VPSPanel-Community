using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class ServerBuildSourceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeploymentContextPersistsSelectedBuildMode(bool serverBuild)
    {
        var context = new ArtifactDeploymentContext("actor", "https://github.com/owner/repo", "main", "test", "workflow.yml", serverBuild);
        var restored = JsonSerializer.Deserialize<ArtifactDeploymentContext>(JsonSerializer.Serialize(context));
        Assert.NotNull(restored);
        Assert.Equal(serverBuild, restored.ServerBuild);
    }

    [Fact]
    public void LegacyDeploymentContextDefaultsToGithubActionsMode()
    {
        const string legacy = """
            {"ActorUserId":"actor","RepositoryUrl":"https://github.com/owner/repo","Branch":"main","ProjectKey":"test","Workflow":"workflow.yml"}
            """;
        var restored = JsonSerializer.Deserialize<ArtifactDeploymentContext>(legacy);
        Assert.NotNull(restored);
        Assert.False(restored.ServerBuild);
    }

    private static DeploymentProject Project() => new()
    {
        Name = "Test", Key = "test", Domain = "test.example",
        RepositoryUrl = "https://github.com/owner/repo", Branch = "main"
    };

    private static GitHubClient Client(Func<HttpRequestMessage, HttpResponseMessage> reply) =>
        new(new HttpClient(new Handler(reply)), new ConfigurationBuilder().Build());

    [Theory]
    [InlineData("HEAD")]
    [InlineData("abcdef")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/")]
    public async Task SourceArchiveRequiresFullCommitBeforeCallingGitHub(string sha)
    {
        var calls = 0;
        var client = Client(_ => { calls++; throw new InvalidOperationException("Unexpected request"); });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        await Assert.ThrowsAsync<GitHubException>(() => client.DownloadSourceArchive(Project(), sha, path, "token", default));
        Assert.Equal(0, calls);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("http://codeload.github.com/owner/repo/zip/sha")]
    [InlineData("https://127.0.0.1/private")]
    [InlineData("https://codeload.github.com.evil.test/archive")]
    [InlineData("https://codeload.github.com:8443/archive")]
    [InlineData("https://user@codeload.github.com/archive")]
    public async Task SourceArchiveRejectsUnsafeRedirectWithoutFollowingIt(string redirect)
    {
        var calls = 0;
        var client = Client(_ =>
        {
            calls++;
            return new(HttpStatusCode.Found) { Headers = { Location = new Uri(redirect) } };
        });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        var error = await Assert.ThrowsAsync<GitHubException>(() => client.DownloadSourceArchive(Project(), new string('a', 40), path, "token", default));
        Assert.Contains("approved", error.Message);
        Assert.Equal(1, calls);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SourceArchivePinsShaAndDoesNotForwardTokenToCodeload()
    {
        var sha = new string('b', 40);
        var calls = 0;
        var client = Client(request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Equal("api.github.com", request.RequestUri!.Host);
                Assert.EndsWith("/zipball/" + sha, request.RequestUri.AbsolutePath);
                Assert.Equal("private-token", request.Headers.Authorization?.Parameter);
                return new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://codeload.github.com/owner/repo/zip/" + sha) } };
            }
            Assert.Equal("codeload.github.com", request.RequestUri!.Host);
            Assert.Null(request.Headers.Authorization);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await client.DownloadSourceArchive(Project(), sha, path, "private-token", default, maxBytes: 3);
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
            Assert.Equal(2, calls);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SourceArchivePreservesAnExistingDestination()
    {
        var client = Client(request => request.RequestUri!.Host == "api.github.com"
            ? new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://codeload.github.com/archive") } }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent([9]) });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        await File.WriteAllBytesAsync(path, [7]);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => client.DownloadSourceArchive(Project(), new string('a', 40), path, "token", default));
            Assert.Equal([7], await File.ReadAllBytesAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task SourceArchiveRemovesFailedPartialDownload(int bytes)
    {
        var client = Client(request => request.RequestUri!.Host == "api.github.com"
            ? new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://codeload.github.com/archive") } }
            : new(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableMemoryStream(new byte[bytes])) });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await Assert.ThrowsAsync<GitHubException>(() => client.DownloadSourceArchive(Project(), new string('a', 40), path, "token", default, maxBytes: 3));
            Assert.False(File.Exists(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("SMTP_PASSWORD=secret")]
    [InlineData("DATABASE_URL=postgres://private")]
    [InlineData("NEXT_PUBLIC_OK=value\nSECRET_TOKEN=private")]
    [InlineData("next_public_url=https://example.test")]
    [InlineData("PUBLIC_URL=ok\nBAD-KEY=value")]
    public async Task PublicBuildVariablesRejectUnmarkedSecretsBeforeWriting(string variables)
    {
        var settings = new ProjectDeploymentSettings(null!, null!);
        await Assert.ThrowsAsync<ArgumentException>(() => settings.SetPublicBuildVariables(Guid.NewGuid(), variables, default));
    }

    [Fact]
    public async Task ContentsReadInstallationIsEligibleForVpsBuildButNotLegacyActions()
    {
        var json = """
            {"installations":[
              {"id":1,"account":{"login":"read-only"},"permissions":{"contents":"read"}},
              {"id":2,"account":{"login":"full"},"permissions":{"contents":"write","workflows":"write","actions":"write"}},
              {"id":3,"account":{"login":"no-contents"},"permissions":{"actions":"write"}},
              {"id":4,"account":{"login":"suspended"},"permissions":{"contents":"write","workflows":"write","actions":"write"},"suspended_at":"2026-01-01T00:00:00Z"}
            ]}
            """;
        var client = Client(request =>
        {
            Assert.EndsWith("/user/installations?per_page=100&page=1", request.RequestUri!.PathAndQuery);
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        var installations = await client.Installations("token", default);
        Assert.Equal(3, installations.Count);
        Assert.True(installations.Single(item => item.Id == 1).CanRead);
        Assert.False(installations.Single(item => item.Id == 1).CanDeploy);
        Assert.True(installations.Single(item => item.Id == 2).CanRead);
        Assert.True(installations.Single(item => item.Id == 2).CanDeploy);
        Assert.False(installations.Single(item => item.Id == 3).CanRead);
        Assert.False(installations.Single(item => item.Id == 3).CanDeploy);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(reply(request));
    }

    private sealed class NonSeekableMemoryStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}

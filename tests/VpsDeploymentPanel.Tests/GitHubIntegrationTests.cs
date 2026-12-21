using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Controllers;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class GitHubIntegrationTests
{
    [Fact]
    public async Task WorkflowDispatchShowsBoundedGitHubValidationMessage()
    {
        var client = new GitHubClient(new HttpClient(new ReplyHandler(_ => new(HttpStatusCode.UnprocessableEntity)
        { Content = new StringContent("{\"message\":\"Workflow does not have workflow_dispatch trigger\"}") })), new ConfigurationBuilder().Build());
        var project = new DeploymentProject { Id = Guid.NewGuid(), Name = "Test", Key = "test", Domain = "example.com",
            RepositoryUrl = "https://github.com/owner/repo", Branch = "main", Environment = "Production" };
        var error = await Assert.ThrowsAsync<GitHubException>(() => client.DispatchBuild(project, "panel-test", "token", default));
        Assert.Contains("Workflow does not have workflow_dispatch trigger", error.Message);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("untrusted-code", "untrusted-state")]
    public async Task OAuthCallbackWithoutCorrelationCannotReachTokenExchange(string? code, string? state)
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=unused;Database=unused").Options);
        var protection = new EphemeralDataProtectionProvider();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var client = new GitHubClient(new HttpClient(new ReplyHandler(_ => throw new InvalidOperationException("Must not reach GitHub"))), new ConfigurationBuilder().Build());
        var controller = new GitHubController(client, new GitHubConnectionStore(db, protection), db, protection, cache)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<BadRequestObjectResult>(await controller.Callback(code, state, null, default));
    }

    [Fact]
    public async Task BranchPickerReadsAllPages()
    {
        var pages = 0;
        var client = new GitHubClient(new HttpClient(new ReplyHandler(_ =>
        {
            pages++;
            var names = Enumerable.Range(0, pages == 1 ? 100 : 2).Select(index => new { name = $"branch-{pages}-{index}" });
            return new(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(names)) };
        })), new ConfigurationBuilder().Build());
        Assert.Equal(102, (await client.Branches("owner/repo", "token", default)).Count);
        Assert.Equal(2, pages);
    }

    [Fact]
    public async Task OAuthExchangeUsesPkceAndReadsIdentityBeforeSavingConnection()
    {
        var options = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["GitHub:ClientId"] = "client", ["GitHub:ClientSecret"] = "secret", ["GitHub:AppSlug"] = "test-app",
            ["GitHub:CallbackUrl"] = "https://panel.example/GitHub/Callback" }).Build();
        var posts = new List<string>();
        var client = new GitHubClient(new HttpClient(new ReplyHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"test-token\",\"refresh_token\":\"refresh\",\"expires_in\":28800,\"refresh_token_expires_in\":100000}") };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"login\":\"test-user\"}") };
        })), options);
        var token = await client.Exchange("code", "pkce-verifier", default);
        Assert.Equal("test-user", token.Login);
        Assert.Equal("refresh", token.RefreshToken);
        Assert.Contains("code_verifier=pkce-verifier", Assert.Single(posts));
        Assert.True(token.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public void DetectsReactAndWebApiMonorepoWithoutTreatingDotNetLibrariesAsApps()
    {
        var manifests = new Dictionary<string, string>
        {
            ["frontend/package.json"] = "{\"dependencies\":{\"react\":\"19\",\"vite\":\"7\"}}",
            ["backend/Api.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["shared/Library.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />"
        };
        var apps = RepositoryDetection.Detect(manifests, manifests.Keys.Append("frontend/pnpm-lock.yaml"));
        var pair = Assert.Single(apps, app => app.Template == "fullstack");
        Assert.Equal(2, pair.Components.Count);
        Assert.Equal("pnpm", pair.Components[0].PackageManager);
        Assert.Equal("backend/Api.csproj", pair.Components[1].ProjectFile);
        Assert.Equal("/api", pair.Components[1].Route);
        Assert.DoesNotContain(apps, app => app.Name.Contains("Library"));
    }

    [Fact]
    public void NextJsIsNotSuggestedAsStaticReact()
    {
        var manifests = new Dictionary<string, string> { ["package.json"] = "{\"dependencies\":{\"react\":\"19\",\"next\":\"16\"}}" };
        var app = Assert.Single(RepositoryDetection.Detect(manifests, manifests.Keys));
        Assert.Equal("nextjs", app.Template);
        Assert.Equal(ComponentTechnology.NextJs, app.Components[0].Technology);
        Assert.Null(app.Components[0].ProjectFile);
        Assert.Contains("Next.js", app.Note);
    }

    [Fact]
    public void DetectionIgnoresMalformedPackagesTraversalAndGeneratedDependencies()
    {
        var manifests = new Dictionary<string, string> { ["package.json"] = "invalid", ["../Dockerfile"] = "FROM image", ["node_modules/lib/Dockerfile"] = "FROM image" };
        Assert.Empty(RepositoryDetection.Detect(manifests, manifests.Keys));
        Assert.False(RepositoryDetection.IsManifest("/root/Dockerfile"));
        Assert.False(RepositoryDetection.IsManifest("folder/../Dockerfile"));
    }

    [Fact]
    public void DockerfilePathIsRelativeToItsBuildContextAndStaticWebsiteUsesOwnFolder()
    {
        var apps = RepositoryDetection.Detect(new Dictionary<string, string> { ["api/Dockerfile"] = "FROM image" }, ["api/Dockerfile", "site/index.html"]);
        var docker = Assert.Single(apps, app => app.Template == "docker");
        Assert.Equal("api", docker.Components[0].SourceDirectory);
        Assert.Equal("Dockerfile", docker.Components[0].ProjectFile);
        Assert.Equal("site", apps.Single(app => app.Template == "static").Components[0].SourceDirectory);
    }

    [Fact]
    public void DockerDetectionFindsRepositoryRootContextForNestedProductionDockerfiles()
    {
        var manifests = new Dictionary<string, string>
        {
            ["deploy/production/api.Dockerfile"] = "FROM dotnet-sdk AS build\nCOPY [\"./src/Api/Api.csproj\", \"src/Api/\"]\nFROM dotnet-runtime\nCOPY --from=build /publish .\nEXPOSE 5481/tcp",
            ["apps/web/Dockerfile"] = "FROM node AS build\nEXPOSE 80\nCOPY package.json pnpm-workspace.yaml ./\nCOPY apps/web/package.json apps/web/\nFROM node\nEXPOSE 3481",
            ["apps/web/package.json"] = "{\"dependencies\":{\"next\":\"16\"}}"
        };
        var paths = manifests.Keys.Concat(["package.json", "pnpm-workspace.yaml", "src/Api/Api.csproj", "site/index.html"]);
        var apps = RepositoryDetection.Detect(manifests, paths, dockerOnly: true);

        Assert.Collection(apps.Select(app => Assert.Single(app.Components)),
            web => { Assert.Equal(".", web.SourceDirectory); Assert.Equal("apps/web/Dockerfile", web.ProjectFile); Assert.Equal(3481, web.Port); },
            api => { Assert.Equal(".", api.SourceDirectory); Assert.Equal("deploy/production/api.Dockerfile", api.ProjectFile); Assert.Equal(5481, api.Port); });
    }

    [Fact]
    public void DockerDetectionKeepsLocalContextAndLeavesAmbiguousPortsUnset()
    {
        var manifests = new Dictionary<string, string>
        {
            ["backend/Dockerfile.production"] = "FROM image\nCOPY package.json .\nEXPOSE 80 443",
            ["backend/Dockerfile.dockerignore"] = "node_modules"
        };
        var app = Assert.Single(RepositoryDetection.Detect(manifests, manifests.Keys.Concat(["backend/package.json", "package.json"])));
        var component = Assert.Single(app.Components);
        Assert.Equal("backend", component.SourceDirectory);
        Assert.Equal("Dockerfile.production", component.ProjectFile);
        Assert.Null(component.Port);
    }

    [Fact]
    public async Task GitHubErrorsDoNotExposeUpstreamTokensOrResponseBodies()
    {
        var client = new GitHubClient(new HttpClient(new ReplyHandler(_ => new(HttpStatusCode.Unauthorized)
            { Content = new StringContent("sensitive-upstream-response") })), new ConfigurationBuilder().Build());
        var error = await Assert.ThrowsAsync<GitHubException>(() => client.Branches("owner/repo", "secret-token", default));
        Assert.Contains("Reconnect", error.Message);
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain("upstream", error.Message);
    }

    [Fact]
    public async Task DetectionPinsTreeReadToTheSelectedBranchCommitAndSkipsSymlinks()
    {
        var calls = new List<string>();
        var client = new GitHubClient(new HttpClient(new ReplyHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            calls.Add(url);
            var body = url.Contains("/branches/") ? "{\"commit\":{\"sha\":\"commit123\"}}"
                : url.Contains("/git/trees/") ? "{\"truncated\":false,\"tree\":[{\"path\":\"Dockerfile\",\"type\":\"blob\",\"mode\":\"120000\",\"sha\":\"link\"}]}"
                : throw new InvalidOperationException("Symlink must not be read");
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        })), new ConfigurationBuilder().Build());
        Assert.Empty(await client.Detect("owner/repo", "feature/test", "secret-token", default));
        Assert.Contains(calls, url => url.Contains("/branches/feature%2Ftest"));
        Assert.Contains(calls, url => url.Contains("/git/trees/commit123?recursive=1"));
    }

    [Theory]
    [InlineData("https://evil.test/repo")]
    [InlineData("owner/../repo")]
    [InlineData("owner/repo?token=secret")]
    public void RejectsRepositoryValuesThatCouldEscapeFixedApiPaths(string repository) =>
        Assert.Throws<GitHubException>(() => GitHubClient.RepositoryPath(repository));

    [Fact]
    public void OnlyOAuthCallbackAllowsAnonymousAccess()
    {
        Assert.Equal("Administrators", Assert.Single(typeof(GitHubController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Roles);
        Assert.Equal("Callback", Assert.Single(typeof(GitHubController).GetMethods(), method => method.IsDefined(typeof(AllowAnonymousAttribute), true)).Name);
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
}

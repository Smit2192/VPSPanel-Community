using Microsoft.EntityFrameworkCore;
using System.Reflection;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Text;

namespace VpsDeploymentPanel.Tests;

public sealed class ArtifactWorkflowTests
{
    [Fact]
    public void NextStandaloneArtifactIncludesStaticAssetsAndPublicFiles()
    {
        var project = new DeploymentProject { Name = "Next", Key = "next", Domain = "next.example", RepositoryUrl = "https://github.com/example/next",
            Components = [new() { Name = "Website", Technology = ComponentTechnology.Node, SourceDirectory = ".", OutputDirectory = ".next", ProjectFile = "standalone/server.js", Port = 3001, DeploymentDestination = "app" }] };
        var yaml = new GitHubWorkflowGenerator(new ProjectConfigurationValidator()).GenerateArtifact(project);
        Assert.Contains("$destination/standalone/.next/static", yaml);
        Assert.Contains("$destination/standalone/public", yaml);
    }

    [Fact]
    public void NodeBuildReceivesDatabaseUrlFromRepositorySecret()
    {
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = "https://github.com/example/site",
            Components = [new() { Name = "Website", Technology = ComponentTechnology.React, SourceDirectory = ".", OutputDirectory = "standalone", DeploymentDestination = "app" }] };
        var yaml = new GitHubWorkflowGenerator(new ProjectConfigurationValidator()).GenerateArtifact(project);
        Assert.Contains("DATABASE_URL: ${{ secrets.DATABASE_URL }}", yaml);
        Assert.Contains("npm ci", yaml);
    }

    [Fact]
    public void ArtifactWorkflowRequiresExplicitRequestAndNeverNeedsFtpCredentials()
    {
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = "https://github.com/example/site",
            Components = [new() { Name = "Website", Technology = ComponentTechnology.Static, SourceDirectory = ".", OutputDirectory = ".", DeploymentDestination = "app" }] };
        var yaml = new GitHubWorkflowGenerator(new ProjectConfigurationValidator()).GenerateArtifact(project);
        Assert.StartsWith("# Managed by VPS Panel project " + project.Id, yaml);
        Assert.Contains("panel_request_id", yaml);
        Assert.Contains("actions/upload-artifact@", yaml);
        Assert.Contains("include-hidden-files: true", yaml);
        Assert.DoesNotContain("FTP_PASSWORD", yaml);
        Assert.DoesNotContain("protocol: ftps", yaml);
        Assert.DoesNotContain("  push:", yaml);
        Assert.DoesNotContain("environment:", yaml);
    }

    [Fact]
    public void EachComponentBuildUsesItsOwnRepositoryAndStagesOnlyItsFiles()
    {
        var frontend = new DeploymentComponent { Name = "Frontend", Technology = ComponentTechnology.React, SourceDirectory = ".",
            OutputDirectory = "dist", DeploymentDestination = "web", Route = "/", RepositoryUrl = "https://github.com/example/frontend", Branch = "preview" };
        var backend = new DeploymentComponent { Name = "API", Technology = ComponentTechnology.AspNetCore, SourceDirectory = ".",
            ProjectFile = "src/Server.csproj", OutputDirectory = "publish", DeploymentDestination = "api", Route = "/api", Port = 5001,
            RepositoryUrl = "https://github.com/example/backend", Branch = "release" };
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = frontend.RepositoryUrl,
            Strategy = DeploymentStrategy.ComponentRepositories, Components = [frontend, backend] };
        var generator = new GitHubWorkflowGenerator(new ProjectConfigurationValidator());

        var web = generator.GenerateArtifact(project, frontend);
        var api = generator.GenerateArtifact(project, backend);

        Assert.Contains("name: panel-" + frontend.Id.ToString("N"), web);
        Assert.Contains("DEPLOYMENT_DESTINATION: \"web\"", web);
        Assert.DoesNotContain("dotnet publish", web);
        Assert.Contains("name: panel-" + backend.Id.ToString("N"), api);
        Assert.Contains("DEPLOYMENT_DESTINATION: \"api\"", api);
        Assert.DoesNotContain("npm ci", api);
        var source = DeploymentRequests.GitHubSource(project, backend);
        Assert.Equal("example/backend", GitHubClient.RepositoryName(source.RepositoryUrl));
        Assert.Equal("release", source.Branch);
        Assert.EndsWith(backend.Id.ToString("N") + ".yml", GitHubClient.WorkflowName(source));
    }

    [Fact]
    public void DockerBuildArgumentsAreScopedToTheDockerComponentInBothWorkflowTypes()
    {
        var web = new DeploymentComponent { Name = "Web", Technology = ComponentTechnology.Docker, SourceDirectory = ".",
            ProjectFile = "apps/web/Dockerfile", OutputDirectory = ".", DeploymentDestination = "web", Route = "/", Port = 3481,
            RepositoryUrl = "https://github.com/example/web", Branch = "main" };
        var api = new DeploymentComponent { Name = "API", Technology = ComponentTechnology.Docker, SourceDirectory = ".",
            ProjectFile = "deploy/api.Dockerfile", OutputDirectory = ".", DeploymentDestination = "api", Route = "/api", Port = 5481,
            RepositoryUrl = "https://github.com/example/api", Branch = "main" };
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = web.RepositoryUrl,
            Strategy = DeploymentStrategy.ComponentRepositories, Components = [web, api] };
        var generator = new GitHubWorkflowGenerator(new ProjectConfigurationValidator());
        const string value = "https://api.example.test/?region=us&preview=true";
        var arguments = new Dictionary<Guid, Dictionary<string, string>> { [web.Id] = new() { ["NEXT_PUBLIC_API_URL"] = value } };
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"--build-arg\0NEXT_PUBLIC_API_URL={value}\0"));

        var webWorkflow = generator.GenerateArtifact(project, web, componentBuildArguments: arguments);
        Assert.Contains($"BUILD_ARGUMENTS: \"{encoded}\"", webWorkflow);
        Assert.Contains("docker build \"${build_args[@]}\"", webWorkflow);
        Assert.DoesNotContain("BUILD_ARGUMENTS:", generator.GenerateArtifact(project, api, componentBuildArguments: arguments));

        project.Strategy = DeploymentStrategy.Together;
        var ftpsWorkflow = generator.Generate(project, arguments);
        var buildArgsLine = Assert.Single(ftpsWorkflow.Split('\n'), line => line.Contains("BUILD_ARGUMENTS:"));
        Assert.Contains(encoded, buildArgsLine);
    }

    [Fact]
    public void DockerBuildArgumentsSettingKindFitsTheCredentialColumn()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=unused;Database=unused").Options);
        var maxLength = db.Model.FindEntityType(typeof(DeploymentCredential))!
            .FindProperty(nameof(DeploymentCredential.Kind))!.GetMaxLength()!.Value;
        var field = typeof(ProjectDeploymentSettings).GetField("DockerBuildArgumentsKind", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        var kind = Assert.IsType<string>(field.GetRawConstantValue());

        Assert.InRange(kind.Length, 1, maxLength);
    }

    [Fact]
    public void GitHubRepositoryExtractionDoesNotAcceptExternalOrCredentialUrls()
    {
        Assert.Equal("owner/repo", GitHubClient.RepositoryName("https://github.com/owner/repo.git"));
        Assert.Throws<GitHubException>(() => GitHubClient.RepositoryName("https://evil.test/owner/repo"));
        Assert.Throws<GitHubException>(() => GitHubClient.RepositoryName("https://token@github.com/owner/repo"));
    }

    [Fact]
    public async Task ExistingUnmanagedWorkflowIsNeverOverwritten()
    {
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = "https://github.com/owner/repo" };
        var writes = 0;
        var client = new GitHubClient(new HttpClient(new FakeHandler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            var body = request.RequestUri!.AbsolutePath.Contains("/contents/")
                ? "{\"content\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("# User-owned workflow")) + "\",\"sha\":\"old\"}"
                : "{\"default_branch\":\"main\"}";
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        })), new ConfigurationBuilder().Build());
        var error = await Assert.ThrowsAsync<GitHubException>(() => client.InstallBuildWorkflow(project, "workflow", "token", default));
        Assert.Contains("not overwritten", error.Message);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task ArtifactRedirectCannotTargetAnInternalOrUnapprovedHost()
    {
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = "https://github.com/owner/repo" };
        var client = new GitHubClient(new HttpClient(new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/zip"))
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("http://127.0.0.1/private");
                return response;
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"artifacts\":[{\"id\":1,\"name\":\"panel-" + project.Id.ToString("N") + "\",\"expired\":false,\"size_in_bytes\":100}]}") };
        })), new ConfigurationBuilder().Build());
        var target = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        var error = await Assert.ThrowsAsync<GitHubException>(() => client.DownloadBuild(project, 1, target, "token", default));
        Assert.Contains("approved", error.Message);
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task DownloadEnforcesThe2000MiBDefaultAtTheByteBoundary(int extraBytes, bool accepted)
    {
        var project = new DeploymentProject { Name = "Test", Key = "test", Domain = "test.example", RepositoryUrl = "https://github.com/owner/repo" };
        var advertisedBytes = 2000L * 1024 * 1024 + extraBytes;
        var client = new GitHubClient(new HttpClient(new FakeHandler(request =>
        {
            if (request.RequestUri!.Host == "test.blob.core.windows.net")
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
            if (request.RequestUri.AbsolutePath.EndsWith("/zip"))
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri("https://test.blob.core.windows.net/artifact");
                return response;
            }
            var artifacts = new[] { new { id = 1, name = $"panel-{project.Id:N}", expired = false, size_in_bytes = advertisedBytes } };
            return new(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new { artifacts }) };
        })), new ConfigurationBuilder().Build());
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            if (accepted)
            {
                await client.DownloadBuild(project, 1, path, "token", default);
                Assert.Equal(1, new FileInfo(path).Length);
            }
            else
            {
                var error = await Assert.ThrowsAsync<GitHubException>(() => client.DownloadBuild(project, 1, path, "token", default));
                Assert.Contains("2000 MiB limit", error.Message);
                Assert.False(File.Exists(path));
            }
        }
        finally { File.Delete(path); }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
}

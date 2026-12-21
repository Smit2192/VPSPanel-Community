using System.Text.Json;
using Microsoft.Extensions.Configuration;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class GitHubWorkflowGeneratorTests
{
    private readonly GitHubWorkflowGenerator _generator = new(new ProjectConfigurationValidator());

    [Fact]
    public void SelfHostedSettingTargetsOnlyThePanelRunner()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GitHub:UseSelfHostedRunner"] = "true"
        }).Build();
        var generator = new GitHubWorkflowGenerator(new ProjectConfigurationValidator(), configuration);
        var project = Project(ComponentTechnology.Static, ".", ".", null);

        Assert.Contains("runs-on: [self-hosted, linux, vps-panel]", generator.Generate(project));
        Assert.Contains("runs-on: [self-hosted, linux, vps-panel]", generator.GenerateArtifact(project));
        Assert.Contains("runs-on: ubuntu-latest", _generator.Generate(project));
    }

    [Theory]
    [InlineData("release/staging", "release/staging")]
    [InlineData("!release+hotfix", "\\!release\\+hotfix")]
    public void FtpWorkflowMatchesTheConfiguredBranchLiterally(string branch, string expectedFilter)
    {
        var project = Project(ComponentTechnology.Static, ".", ".", null);
        project.Branch = branch;

        var branchFilter = Assert.Single(_generator.Generate(project).Split('\n'), line => line.StartsWith("      - \"", StringComparison.Ordinal));

        Assert.Equal(expectedFilter, JsonSerializer.Deserialize<string>(branchFilter[8..].Trim()));
    }

    [Fact]
    public void SingleDotNetProjectProducesOnlyItsBuildToolchainAndUploadMarker()
    {
        var project = Project(ComponentTechnology.AspNetCore, "backend", "publish", "backend/Api.csproj");
        var yaml = _generator.Generate(project);
        Assert.Contains("actions/setup-dotnet@", yaml);
        Assert.DoesNotContain("actions/setup-node@", yaml);
        Assert.DoesNotContain("WEB_ENTRY_POINT:", yaml);
        Assert.Contains("dotnet publish", yaml);
        Assert.Contains("ENTRY_POINT: \"Api.dll\"", yaml);
        Assert.Contains("-getProperty:IsTestProject", yaml);
        Assert.Contains("No test projects were found. Skipping tests.", yaml);
        Assert.Contains("dotnet test \"$test_project\" -c Release", yaml);
        Assert.DoesNotContain("dotnet test \"$PROJECT_FILE\" --no-restore", yaml);
        Assert.Contains("server: ${{ vars.FTP_SERVER }}", yaml);
        Assert.Contains("server-dir: /incoming/app/", yaml);
        Assert.Contains("deploy-id.txt", yaml);
        Assert.Contains("${{ secrets.FTP_PASSWORD }}", yaml);
        Assert.Contains("protocol: ftps", yaml);
        Assert.Contains("contents: read", yaml);
        Assert.Contains("cancel-in-progress: false", yaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AspNetCoreHostedReactStagesThePublishedSiteWithTheApplicationDll(bool artifact)
    {
        var project = Project(ComponentTechnology.AspNetCore, "src/InfiHR.API", "publish", "src/InfiHR.API/InfiHR.API.csproj");
        project.Strategy = DeploymentStrategy.AspNetCoreHostedReact;

        var yaml = artifact ? _generator.GenerateArtifact(project) : _generator.Generate(project);

        Assert.Contains("actions/setup-node@", yaml);
        Assert.Contains("dotnet publish", yaml);
        Assert.Contains("OUTPUT_PATH: \"src/InfiHR.API/publish\"", yaml);
        Assert.Contains("ENTRY_POINT: \"InfiHR.API.dll\"", yaml);
        Assert.Contains("WEB_ENTRY_POINT: \"wwwroot/index.html\"", yaml);
        Assert.Contains("if [ ! -f \"$output/$WEB_ENTRY_POINT\" ]; then", yaml);
        Assert.Contains("DEPLOYMENT_DESTINATION: \".\"", yaml);
        Assert.DoesNotContain("Build component 2", yaml);
        Assert.DoesNotContain("DEPLOYMENT_DESTINATION: \"web\"", yaml);
    }

    [Fact]
    public void SwitchingAnExistingReactAndApiProjectKeepsItsBackendLocation()
    {
        var project = Project(ComponentTechnology.React, "src/InfiHR.API/ClientApp", "dist", null);
        project.Strategy = DeploymentStrategy.AspNetCoreHostedReact;
        project.Components.Add(new DeploymentComponent
        {
            Name = "API", Technology = ComponentTechnology.AspNetCore, SourceDirectory = "src/InfiHR.API",
            ProjectFile = "src/InfiHR.API/InfiHR.API.csproj", OutputDirectory = "publish",
            DeploymentDestination = "api", Port = 5051, Route = "/api"
        });

        var yaml = _generator.GenerateArtifact(project);
        var components = ProvisioningComponentRequest.ForProject(project);

        Assert.DoesNotContain("Build component 1 (React)", yaml);
        Assert.DoesNotContain("OUTPUT_PATH: \"dist\"", yaml);
        Assert.Contains("WEB_ENTRY_POINT: \"wwwroot/index.html\"", yaml);
        Assert.Contains("DEPLOYMENT_DESTINATION: \"api\"", yaml);
        Assert.False(components[0].HostsReact);
        Assert.True(components[1].HostsReact);
        Assert.Equal("api", components[1].DeploymentDestination);
    }

    [Fact]
    public void TwoComponentsStageSeparateDestinationsAndUploadApplicationBeforeMarker()
    {
        var project = Project(ComponentTechnology.React, "frontend", "dist", null);
        project.Components.Add(new DeploymentComponent
        {
            Name = "api", Technology = ComponentTechnology.AspNetCore, SourceDirectory = "backend", ProjectFile = "backend/Api.csproj",
            OutputDirectory = "publish", DeploymentDestination = "api", Port = 5051
        });
        var yaml = _generator.Generate(project);
        Assert.Contains("DEPLOYMENT_DESTINATION: \"app\"", yaml);
        Assert.Contains("DEPLOYMENT_DESTINATION: \"api\"", yaml);
        Assert.Contains("ENTRY_POINT: \"index.html\"", yaml);
        Assert.DoesNotContain("WEB_ENTRY_POINT:", yaml);
        Assert.Contains("if [ ! -f \"$output/$ENTRY_POINT\" ]; then", yaml);
        Assert.DoesNotContain("exclude: |", yaml);
        Assert.Contains("rsync -a --exclude='.git' --exclude='.env*' --exclude='.ftp-staging'", yaml);
        var application = yaml.IndexOf("name: Upload application to FTP staging", StringComparison.Ordinal);
        var marker = yaml.IndexOf("name: Upload marker after application files", StringComparison.Ordinal);
        Assert.True(application >= 0 && marker > application);
        Assert.Contains("dangerous-clean-slate: false", yaml);
    }

    [Fact]
    public void UsesFixedTechnologyCommandsInsteadOfComponentCommandOverrides()
    {
        var project = Project(ComponentTechnology.React, "frontend", "dist", null);
        project.Components[0].BuildCommand = "echo ${{ secrets.FTPS_PASSWORD }}";
        var yaml = _generator.Generate(project);
        Assert.Contains("npm run build", yaml);
        Assert.DoesNotContain("echo", yaml);
    }

    [Fact]
    public void InstallsPanelManagedNodePackagesBeforeBuild()
    {
        var project = Project(ComponentTechnology.React, "frontend", "dist", null);
        project.Components[0].NodePackages.Add(new NodePackage { ComponentId = project.Components[0].Id, Name = "axios", Version = "^1.7.0" });
        var yaml = _generator.Generate(project);
        Assert.Contains("npm install --no-save --package-lock=false 'axios@^1.7.0'", yaml);
    }

    [Theory]
    [InlineData(ComponentTechnology.React)]
    [InlineData(ComponentTechnology.Node)]
    public void PnpmWorkflowKeepsOptionalTestFlagWithThePackageManager(ComponentTechnology technology)
    {
        var project = Project(technology, ".", "dist", technology == ComponentTechnology.Node ? "server.js" : null);
        project.Components[0].PackageManager = "pnpm";
        if (technology == ComponentTechnology.Node) project.Components[0].Port = 3101;

        var yaml = _generator.GenerateArtifact(project);

        Assert.Contains("pnpm run --if-present test", yaml);
        Assert.DoesNotContain("pnpm test --if-present", yaml);
    }

    [Fact]
    public void NodeDeploymentValidatesItsEntryPointAndUploadsBundledDependencies()
    {
        var project = Project(ComponentTechnology.Node, "frontend", ".next/standalone", "server.js");
        project.Components[0].Port = 3101;

        var yaml = _generator.Generate(project);
        var marker = yaml.IndexOf("name: Upload marker after application files", StringComparison.Ordinal);

        Assert.Contains("ENTRY_POINT: \"server.js\"", yaml);
        Assert.Contains("Missing required deployment file", yaml[..marker]);
        Assert.Contains("exclude: |", yaml[..marker]);
        Assert.Contains("**/.git*/**", yaml[..marker]);
        Assert.DoesNotContain("**/node_modules/**", yaml[..marker]);
        Assert.DoesNotContain("exclude: |", yaml[marker..]);
    }

    [Fact]
    public void NextJsStagesAnImageThatRunsTheStandardProductionServer()
    {
        var project = Project(ComponentTechnology.NextJs, "frontend", ".next", null);
        project.Components[0].Port = 3101;
        project.RuntimeKey = "original-host-key";

        var yaml = _generator.Generate(project);

        Assert.Contains("Build Next.js image", yaml);
        Assert.Contains("SOURCE_PATH: \"frontend\"", yaml);
        Assert.Contains("vps-panel-original-host-key-1:", yaml);
        Assert.Contains("        run: |\n          set -euo pipefail\n          context=$(mktemp -d)", yaml.ReplaceLineEndings("\n"));
        Assert.Contains("docker build --file -", yaml);
        Assert.Contains("RUN npm test --if-present && npm run build", yaml);
        Assert.Contains("CMD [\"./node_modules/.bin/next\", \"start\", \"--hostname\", \"0.0.0.0\"]", yaml);
        Assert.Contains("docker save --output \"$destination/vps-docker-image.tar\"", yaml);
        Assert.Contains("$destination/vps-docker-image.env", yaml);
        Assert.DoesNotContain("index.html", yaml);
        Assert.DoesNotContain("standalone", yaml);
        Assert.DoesNotContain("DOCKERFILE_PATH", yaml);
    }

    [Fact]
    public void DashboardKeyChangeKeepsDockerRuntimeIdentity()
    {
        var project = Project(ComponentTechnology.Docker, ".", ".", "Dockerfile");
        project.Components[0].Port = 3101;
        project.Key = "new-dashboard-key";
        project.RuntimeKey = "original-host-key";
        var yaml = _generator.Generate(project);
        Assert.Contains("vps-panel-original-host-key-1", yaml);
        Assert.DoesNotContain("vps-panel-new-dashboard-key-1", yaml);
    }

    private static DeploymentProject Project(ComponentTechnology technology, string source, string output, string? projectFile) => new()
    {
        Name = "Example", Key = "example", Domain = "example.com", RepositoryUrl = "https://github.com/acme/example",
        Components = [new DeploymentComponent
        {
            Name = "app", Technology = technology, SourceDirectory = source, OutputDirectory = output,
            ProjectFile = projectFile, DeploymentDestination = "app", Port = technology == ComponentTechnology.AspNetCore ? 5051 : null
        }]
    };
}

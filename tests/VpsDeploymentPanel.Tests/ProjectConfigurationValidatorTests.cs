using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class ProjectConfigurationValidatorTests
{
    private readonly ProjectConfigurationValidator _validator = new();

    [Fact]
    public void AcceptsSingleAspNetCoreComponentAtRepositoryRoot()
    {
        var project = ProjectWith(Component("api", ComponentTechnology.AspNetCore, ".", "app", "src/Api.csproj", 5051));
        Assert.Empty(_validator.Validate(project));
    }

    [Theory]
    [InlineData("release/staging")]
    [InlineData("feature/CI+updates")]
    public void AcceptsDeploymentBranchNames(string branch) =>
        Assert.True(ProjectConfigurationValidator.IsBranchName(branch));

    [Theory]
    [InlineData("HEAD")]
    [InlineData("@")]
    [InlineData("release//staging")]
    [InlineData("feature/.hidden")]
    [InlineData("feature/name.lock")]
    [InlineData("release\tstaging")]
    [InlineData("release\r\nmain")]
    public void RejectsInvalidDeploymentBranchNames(string branch) =>
        Assert.False(ProjectConfigurationValidator.IsBranchName(branch));

    [Fact]
    public void AcceptsIndependentReactAndDotNetComponentsWithSeparateTargets()
    {
        var project = ProjectWith(
            Component("frontend", ComponentTechnology.React, "frontend", "dist", null, null),
            Component("api", ComponentTechnology.AspNetCore, "backend", "publish", "backend/Api.csproj", 5051));
        Assert.Empty(_validator.Validate(project));
    }

    [Fact]
    public void AspNetCoreHostedReactAllowsTheExistingReactComponentButRejectsAnUnrelatedComponent()
    {
        var project = ProjectWith(Component("app", ComponentTechnology.AspNetCore, ".", "app", "Api.csproj", 5051));
        project.Strategy = DeploymentStrategy.AspNetCoreHostedReact;
        Assert.Empty(_validator.Validate(project));

        project.Components.Add(Component("frontend", ComponentTechnology.React, "frontend", "dist", null, null));
        Assert.Empty(_validator.Validate(project));

        project.Components[1].Technology = ComponentTechnology.Static;
        Assert.Contains(_validator.Validate(project), error => error.Contains("requires one ASP.NET Core component", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("frontend/../../outside")]
    [InlineData("C:/absolute")]
    public void RejectsTraversalAndAbsolutePaths(string source)
    {
        var errors = _validator.Validate(ProjectWith(Component("web", ComponentTechnology.React, source, "dist", null, null)));
        Assert.Contains(errors, e => e.Contains("Source directory"));
    }

    [Fact]
    public void RejectsDuplicatePortsAndDestinations()
    {
        var project = ProjectWith(
            Component("web", ComponentTechnology.React, "web", "dist", null, 5051),
            Component("api", ComponentTechnology.AspNetCore, "api", "publish", "api/Api.csproj", 5051));
        project.Components[1].DeploymentDestination = project.Components[0].DeploymentDestination;
        var errors = _validator.Validate(project);
        Assert.Contains(errors, e => e.Contains("Port 5051"));
        Assert.Contains(errors, e => e.Contains("distinct deployment destination"));
    }

    [Fact]
    public void NextJsRequiresAPortAndUsesNpm()
    {
        var component = Component("web", ComponentTechnology.NextJs, ".", ".next", null, null);
        var project = ProjectWith(component);

        Assert.Contains(_validator.Validate(project), error => error.Contains("requires a service port"));
        component.Port = 3101;
        component.PackageManager = "npm";
        Assert.Empty(_validator.Validate(project));
    }

    [Fact]
    public void RejectsThreeComponents()
    {
        var project = ProjectWith(Component("a", ComponentTechnology.Static, "a", "dist", null, null), Component("b", ComponentTechnology.Static, "b", "dist", null, null));
        project.Components.Add(Component("c", ComponentTechnology.Static, "c", "dist", null, null));
        Assert.Contains(_validator.Validate(project), e => e.Contains("one or two components"));
    }

    private static DeploymentProject ProjectWith(params DeploymentComponent[] components) => new()
    {
        Name = "Example", Key = "example", Domain = "example.com", RepositoryUrl = "https://github.com/acme/example", Components = [.. components]
    };

    private static DeploymentComponent Component(string name, ComponentTechnology technology, string source, string output, string? projectFile, int? port) => new()
    {
        Name = name, Technology = technology, SourceDirectory = source, ProjectFile = projectFile,
        OutputDirectory = output, DeploymentDestination = name, Port = port
    };
}

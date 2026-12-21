using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class ProjectIdentityTests
{
    [Fact]
    public void RenamingProjectKeepsItsPermanentIdentityAndDomains()
    {
        var project = Project();
        var id = project.Id;
        var domain = Assert.Single(project.Domains);
        var component = Assert.Single(project.Components);

        project.Rename("Loan Testing", project.Key);
        Assert.Equal("Loan Testing", project.Name);
        Assert.Equal("loan-staging", project.Key);

        project.Rename("Loan Testing", "loan-testing");
        Assert.Equal("LOAN TESTING", project.NameNormalized);
        Assert.Equal("loan-testing", project.Key);
        Assert.Equal("loan-staging", project.RuntimeKey);
        Assert.Equal(id, project.Id);
        Assert.Same(domain, Assert.Single(project.Domains));
        Assert.Same(component, Assert.Single(project.Components));
        Assert.Equal("vps-panel-loan-staging-1", component.ServiceName);
    }

    [Fact]
    public void RenamingReservesTheNewKeyAndTheExistingHostKey()
    {
        var project = Project();
        project.Rename("Loan Testing", "loan-testing");
        var projects = new[] { project }.AsQueryable();

        Assert.Single(ProjectConfigurationValidator.IdentityConflicts(projects, "loan testing", "another-key"));
        Assert.Single(ProjectConfigurationValidator.IdentityConflicts(projects, "Other", "loan-testing"));
        Assert.Single(ProjectConfigurationValidator.IdentityConflicts(projects, "Other", "loan-staging"));
        Assert.Empty(ProjectConfigurationValidator.IdentityConflicts(projects, "Other", "available-key"));
    }

    [Theory]
    [InlineData("loan-testing", true)]
    [InlineData("a", true)]
    [InlineData("loan/testing", false)]
    [InlineData("loan-", false)]
    [InlineData("loan\n", false)]
    public void ProjectKeyAcceptsOnlySafeIdentifierCharacters(string key, bool valid) =>
        Assert.Equal(valid, ProjectConfigurationValidator.IsProjectKey(key));

    private static DeploymentProject Project() => new()
    {
        Name = "Loan Staging",
        Key = "loan-staging",
        Domain = "loan.example.com",
        RepositoryUrl = "https://github.com/org/loan",
        Domains = [new ProjectDomain { HostName = "loan.example.com", IsPrimary = true }],
        Components = [new DeploymentComponent
        {
            Name = "Application", SourceDirectory = ".", OutputDirectory = "publish",
            DeploymentDestination = "app", ServiceName = "vps-panel-loan-staging-1"
        }]
    };
}

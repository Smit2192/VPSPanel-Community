using System.Text.Json;
using VpsDeploymentPanel.Web.Services;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.ViewModels;
using Xunit;
namespace VpsDeploymentPanel.Tests;
public class ProjectConfigurationImportTests
{
    private static ConfigurationSnapshot Snapshot()=>new(1,DateTimeOffset.UtcNow,"Project",[
        new(Guid.NewGuid(),"Example","example","Description","example.com",null,"https://github.com/org/repo","main","Production",true,"Together",5,
            [new("App","AspNetCore",".","src/App.csproj","dotnet",null,"dotnet publish",null,"publish","app",null,"https://example.com/health","example-app",5001,false)],
            new("ftp.example.com",21,"incoming",30,5,"None"),[new("example.com",true)])]);
    private static List<ImportedProject> Parse(ConfigurationSnapshot snapshot)=>ProjectConfigurationImport.Parse(JsonSerializer.Serialize(snapshot,new JsonSerializerOptions(JsonSerializerDefaults.Web)),new());
    [Fact]
    public void ExportFormatRoundTripsWithNewIdentities()
    {
        var snapshot=Snapshot();var imported=Assert.Single(Parse(snapshot));
        Assert.NotEqual(snapshot.Projects[0].Id,imported.Project.Id);
        Assert.Equal("EXAMPLE",imported.Project.NameNormalized);
        Assert.Equal("dotnet publish",Assert.Single(imported.Project.Components).BuildCommand);
        Assert.Equal(imported.Project.Id,Assert.Single(imported.Domains).ProjectId);
        Assert.Equal("incoming",imported.Deployment!.RemoteDirectory);
        Assert.Equal(imported.Project.Id,imported.Deployment.ProjectId);
    }
    [Fact]
    public void RejectsInvalidVersionNullComponentsAndTraversal()
    {
        var snapshot=Snapshot();
        Assert.Throws<InvalidDataException>(()=>Parse(snapshot with {SchemaVersion=2}));
        var project=snapshot.Projects[0];
        Assert.Throws<InvalidDataException>(()=>Parse(snapshot with {Projects=[project with {Components=null!}]}));
        Assert.Throws<InvalidDataException>(()=>Parse(snapshot with {Projects=[project with {Components=[project.Components[0] with {SourceDirectory="../private"}]}]}));
    }
    [Fact]
    public void RejectsDuplicateProjectsAndOccupiedPorts()
    {
        var snapshot=Snapshot();
        Assert.Throws<InvalidDataException>(()=>Parse(snapshot with {Projects=[snapshot.Projects[0],snapshot.Projects[0]]}));
        var imports=Parse(snapshot);
        Assert.Throws<InvalidDataException>(()=>ProjectConfigurationImport.ValidateConflicts(imports,[],[],[5001]));
        Assert.Throws<InvalidDataException>(()=>ProjectConfigurationImport.ValidateConflicts(imports,[],["EXAMPLE.COM"],[]));
    }
    [Theory]
    [InlineData("null")][InlineData("not json")][InlineData("{}")]
    public void RejectsMalformedImports(string json)=>Assert.Throws<InvalidDataException>(()=>ProjectConfigurationImport.Parse(json,new()));

    [Fact]
    public void ImportsMultipleDomainsAndPreservesRedirectChoices()
    {
        var snapshot=Snapshot();var project=snapshot.Projects[0];
        var domains=new ProjectDomainSnapshot[] {new("example.com",true,true,false,true),new("www.example.com",false,true,true,true),new("example.net",false,false,false,false)};
        var imported=Assert.Single(Parse(snapshot with {Projects=[project with {Domains=domains}]}));
        Assert.Equal(3,imported.Domains.Count);
        Assert.True(imported.Domains.Single(x=>x.HostName=="www.example.com").RedirectToPrimary);
        Assert.False(imported.Domains.Single(x=>x.HostName=="example.net").SslEnabled);
    }

    [Fact]
    public void RejectsOtherProjectsPhysicalKeyAfterDashboardRename()
    {
        var imports=Parse(Snapshot());
        var existing=new DeploymentProject {Name="Renamed",NameNormalized="RENAMED",Key="new-key",RuntimeKey="example",Domain="other.example.org",RepositoryUrl="https://github.com/org/other"};
        Assert.Throws<InvalidDataException>(()=>ProjectConfigurationImport.ValidateConflicts(imports,[existing],[],[]));
    }
}

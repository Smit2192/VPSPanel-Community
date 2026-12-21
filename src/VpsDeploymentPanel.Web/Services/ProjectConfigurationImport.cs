using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.ViewModels;
namespace VpsDeploymentPanel.Web.Services;
public sealed record ImportedProject(DeploymentProject Project, DeploymentConfiguration? Deployment, List<ProjectDomain> Domains);
public static class ProjectConfigurationImport
{
    public const int MaxBytes=1024*1024;
    public static List<ImportedProject> Parse(string json,ProjectConfigurationValidator validator)
    {
        if(System.Text.Encoding.UTF8.GetByteCount(json)>MaxBytes) throw new InvalidDataException("Configuration files must be smaller than 1 MB.");
        ConfigurationSnapshot snapshot;
        try { snapshot=JsonSerializer.Deserialize<ConfigurationSnapshot>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidDataException("The configuration is empty."); }
        catch(JsonException) { throw new InvalidDataException("Invalid JSON. Choose a file produced by Export configuration."); }
        if(snapshot.SchemaVersion!=1 || snapshot.Projects is null || snapshot.Projects.Count is <1 or >50) throw new InvalidDataException("Expected a version 1 configuration containing 1?50 projects.");
        var result=new List<ImportedProject>();
        foreach(var item in snapshot.Projects)
        {
            if(item is null || item.Components is null || item.Components.Count is <1 or >2 || item.Domains is null || item.Domains.Count>20) throw new InvalidDataException("Each project must contain 1?2 components and at most 20 domains.");
            var project=new DeploymentProject { Name=Required(item.Name,"Project name"),Key=Required(item.Key,"Project key").ToLowerInvariant(),Description=item.Description,
                Domain=ProjectDomainRules.Normalize(item.Domain) ?? throw new InvalidDataException("Invalid project domain."),
                ApiSubdomain=Optional(item.ApiSubdomain) is { } api ? ProjectDomainRules.Normalize(api) ?? throw new InvalidDataException("Invalid API subdomain.") : null,RepositoryUrl=Required(item.RepositoryUrl,"Repository URL"),
                Branch=Required(item.Branch,"Branch"),Environment=Required(item.Environment,"Environment"),SslEnabled=item.SslEnabled,Strategy=ParseEnum<DeploymentStrategy>(item.Strategy),RollbackRetention=item.RollbackRetention };
            project.NameNormalized=project.Name.ToUpperInvariant();project.RuntimeKey=project.Key;
            foreach(var component in item.Components)
            {
                if(component is null) throw new InvalidDataException("A component is empty.");
                var value=new DeploymentComponent { ProjectId=project.Id,Name=Required(component.Name,"Component name"),Technology=ParseEnum<ComponentTechnology>(component.Technology),
                    SourceDirectory=Required(component.SourceDirectory,"Source directory").Replace('\\','/'),ProjectFile=Optional(component.ProjectFile)?.Replace('\\','/'),PackageManager=Optional(component.PackageManager),PackageManagerVersion=Optional(component.PackageManagerVersion),
                    BuildCommand=component.BuildCommand,TestCommand=component.TestCommand,OutputDirectory=Required(component.OutputDirectory,"Output directory").Replace('\\','/'),DeploymentDestination=Required(component.DeploymentDestination,"Deployment destination").Replace('\\','/'),
                    Route=Optional(component.Route),HealthCheckUrl=Optional(component.HealthCheckUrl),ServiceName=Optional(component.ServiceName),Port=component.Port,SpaFallback=component.SpaFallback,
                    RepositoryUrl=Optional(component.RepositoryUrl),Branch=Optional(component.Branch) };
                CheckAttributes(value);project.Components.Add(value);
            }
            CheckAttributes(project);
            var domains=new List<ProjectDomain>();
            foreach(var domain in item.Domains)
            {
                if(domain is null) throw new InvalidDataException("Invalid domain entry.");
                var host=ProjectDomainRules.Normalize(domain.HostName);
                var ssl=domain.SslEnabled ?? project.SslEnabled;
                if(host is null || domains.Any(x=>x.HostName==host)) throw new InvalidDataException("Domain hostnames must be valid and unique within each project.");
                if(host.StartsWith("*.", StringComparison.Ordinal) && (domain.IsPrimary || !ssl)) throw new InvalidDataException("A wildcard must be a secondary domain with SSL enabled.");
                domains.Add(new(){ProjectId=project.Id,HostName=host,IsPrimary=domain.IsPrimary,SslEnabled=ssl,RedirectToPrimary=domain.RedirectToPrimary,RedirectHttpToHttps=ssl && domain.RedirectHttpToHttps});
            }
            if(domains.Count(x=>x.IsPrimary)>1) throw new InvalidDataException("A project may have only one primary domain.");
            var primary=domains.FirstOrDefault(x=>x.IsPrimary);
            if(primary is null)
            {
                primary=domains.FirstOrDefault(x=>x.HostName==project.Domain);
                if(primary is null) { primary=new(){ProjectId=project.Id,HostName=project.Domain,SslEnabled=project.SslEnabled,RedirectHttpToHttps=true};domains.Insert(0,primary); }
                primary.IsPrimary=true;
            }
            if(primary.HostName!=project.Domain || primary.RedirectToPrimary || domains.Any(x=>x.IsPrimary && x.RedirectToPrimary)) throw new InvalidDataException("The primary domain must match the project domain and cannot redirect to itself.");
            if(project.ApiSubdomain is not null && domains.All(x=>x.HostName!=project.ApiSubdomain))
                domains.Add(new(){ProjectId=project.Id,HostName=project.ApiSubdomain,SslEnabled=project.SslEnabled,RedirectHttpToHttps=project.SslEnabled});
            if(domains.Count>20) throw new InvalidDataException("A project can have at most 20 domains.");
            project.Domains=domains;
            var errors=validator.Validate(project);
            if(errors.Count>0) throw new InvalidDataException($"{project.Name}: {string.Join(" ",errors)}");
            DeploymentConfiguration? deployment=null;
            if(item.Deployment is {} d)
            {
                deployment=new(){ ProjectId=project.Id,FtpsHost=Required(d.FtpsHost,"FTP host"),FtpsPort=d.FtpsPort,RemoteDirectory=Required(d.RemoteDirectory,"Remote directory"),HealthCheckTimeoutSeconds=d.HealthCheckTimeoutSeconds,HealthCheckRetries=d.HealthCheckRetries,MigrationStrategy=Required(d.MigrationStrategy,"Migration strategy") };
                CheckAttributes(deployment);
                if(Uri.CheckHostName(deployment.FtpsHost)==UriHostNameType.Unknown || d.FtpsPort is <1 or >65535 || d.HealthCheckTimeoutSeconds is <1 or >600 || d.HealthCheckRetries is <1 or >100 || d.RemoteDirectory.Replace('\\','/').Split('/').Contains("..") || d.RemoteDirectory.Any(char.IsControl)) throw new InvalidDataException("Invalid deployment host, port, remote path or health-check limits.");
            }
            result.Add(new(project,deployment,domains));
        }
        ValidateConflicts(result,[],[],[]);
        return result;
    }
    public static void ValidateConflicts(List<ImportedProject> imports,IEnumerable<DeploymentProject> existing,IEnumerable<string> existingDomains,IEnumerable<int> existingPorts)
    {
        var projects=existing.ToArray();var names=projects.Select(x=>x.NameNormalized).ToHashSet(StringComparer.OrdinalIgnoreCase);var keys=projects.SelectMany(x=>new[]{x.Key,x.RuntimeKey}).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hosts=projects.SelectMany(x=>new[]{x.Domain,x.ApiSubdomain}).OfType<string>().Concat(existingDomains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ports=existingPorts.ToHashSet();
        foreach(var item in imports)
        {
            var p=item.Project;
            if(!names.Add(p.NameNormalized) || !keys.Add(p.Key)) throw new InvalidDataException($"Project '{p.Name}' has a name or key already in use. Existing projects are not overwritten.");
            var requested=new[]{p.Domain,p.ApiSubdomain}.OfType<string>().Concat(item.Domains.Select(x=>x.HostName)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var host in requested)
                if(hosts.Any(existingHost=>ProjectDomainRules.Overlaps(existingHost,host))) throw new InvalidDataException($"Domain '{host}' is already assigned to another project.");
            hosts.UnionWith(requested);
            foreach(var port in p.Components.Where(x=>x.Port.HasValue).Select(x=>x.Port!.Value)) if(!ports.Add(port)) throw new InvalidDataException($"Port {port} is already assigned to another component.");
        }
    }
    private static string Required(string? value,string label) => string.IsNullOrWhiteSpace(value)?throw new InvalidDataException($"{label} is required."):value.Trim();
    private static string? Optional(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
    private static T ParseEnum<T>(string value) where T:struct,Enum => Enum.GetNames<T>().Contains(value,StringComparer.OrdinalIgnoreCase)?Enum.Parse<T>(value,true):throw new InvalidDataException($"Unsupported {typeof(T).Name}.");
    private static void CheckAttributes(object value)
    {
        var errors=new List<ValidationResult>();
        if(!Validator.TryValidateObject(value,new ValidationContext(value),errors,true)) throw new InvalidDataException(string.Join(" ",errors.Select(x=>x.ErrorMessage)));
    }
}

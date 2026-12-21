using System.Text.RegularExpressions;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class ProjectConfigurationValidator
{
    private static readonly Regex KeyPattern = new(@"\A[a-z0-9](?:[a-z0-9-]{0,48}[a-z0-9])?\z", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new("^[0-9]+(?:\\.[0-9]+){0,2}(?:-[A-Za-z0-9.-]+)?$", RegexOptions.Compiled);

    public static bool IsProjectKey(string key) => KeyPattern.IsMatch(key);

    public static bool SupportsHostedReact(DeploymentProject project) =>
        project.Components.Count(component => component.Technology == ComponentTechnology.AspNetCore) == 1 &&
        (project.Components.Count == 1 || project.Components.Count == 2 &&
            project.Components.Any(component => component.Technology == ComponentTechnology.React));

    public static bool IsBranchName(string branch) =>
        !string.IsNullOrWhiteSpace(branch) && branch.Length <= 100 && branch is not ("@" or "HEAD") &&
        !branch.StartsWith('-') && !branch.StartsWith('/') && !branch.EndsWith('/') && !branch.EndsWith('.') &&
        !branch.Contains("..", StringComparison.Ordinal) && !branch.Contains("//", StringComparison.Ordinal) &&
        !branch.Contains("@{", StringComparison.Ordinal) && !branch.Any(char.IsControl) &&
        branch.IndexOfAny([' ', '~', '^', ':', '?', '*', '[', '\\']) < 0 &&
        !branch.Split('/').Any(part => part.StartsWith('.') || part.EndsWith(".lock", StringComparison.Ordinal));

    public static IQueryable<DeploymentProject> IdentityConflicts(IQueryable<DeploymentProject> projects, string name, string key)
    {
        var normalizedName = name.ToUpperInvariant();
        return projects.Where(project => project.NameNormalized == normalizedName || project.Key == key || project.RuntimeKey == key);
    }

    public IReadOnlyList<string> Validate(DeploymentProject project)
    {
        var errors = new List<string>();
        if (!IsBranchName(project.Branch)) errors.Add("Enter a valid Git branch name.");
        if (!IsProjectKey(project.Key)) errors.Add("Project key must be lowercase letters, numbers, or internal hyphens.");
        if (!IsDomain(project.Domain)) errors.Add("Enter a valid fully qualified domain name.");
        if (!string.IsNullOrWhiteSpace(project.ApiSubdomain) && !IsDomain(project.ApiSubdomain)) errors.Add("API subdomain must be a valid fully qualified domain name.");
        if (string.Equals(project.Domain, project.ApiSubdomain, StringComparison.OrdinalIgnoreCase)) errors.Add("The primary and API domains must be different.");
        if (!IsRepositoryUrl(project.RepositoryUrl))
            errors.Add("Repository URL must be an HTTPS GitHub repository URL.");
        if (project.UsesComponentRepositories)
        {
            if (project.Components.Count != 2) errors.Add("Separate repositories require two application components.");
            foreach (var component in project.Components)
            {
                if (!IsRepositoryUrl(component.RepositoryUrl)) errors.Add($"Enter an HTTPS GitHub repository URL for {component.Name}.");
                if (!IsBranchName(component.Branch ?? "")) errors.Add($"Enter a valid Git branch for {component.Name}.");
            }
        }
        if (!Enum.IsDefined(project.Strategy)) errors.Add("Choose a supported deployment strategy.");
        if (project.Strategy == DeploymentStrategy.AspNetCoreHostedReact && !SupportsHostedReact(project))
            errors.Add("React hosted by ASP.NET Core requires one ASP.NET Core component and supports one existing React component. The .NET publish output must include wwwroot/index.html.");
        if (project.Environment is not ("Production" or "Staging")) errors.Add("Environment must be Production or Staging.");
        if (project.Components.Count is < 1 or > 2) errors.Add("A project must have one or two components.");
        if (project.RollbackRetention is < 1 or > 100) errors.Add("Rollback retention must be between 1 and 100 releases.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.Ordinal);
        var ports = new HashSet<int>();
        foreach (var component in project.Components)
        {
            if (string.IsNullOrWhiteSpace(component.Name) || !names.Add(component.Name.Trim())) errors.Add("Component names must be non-empty and unique within the project.");
            CheckRelativePath(component.SourceDirectory, "Source directory", errors, allowRepositoryRoot: true);
            CheckRelativePath(component.OutputDirectory, "Output directory", errors, allowRepositoryRoot: true);
            CheckRelativePath(component.DeploymentDestination, "Deployment destination", errors);
            if (!string.IsNullOrWhiteSpace(component.ProjectFile)) CheckRelativePath(component.ProjectFile, "Project file", errors);
            if (!destinations.Add(component.DeploymentDestination)) errors.Add("Each component must have a distinct deployment destination.");
            if (component.Port is < 1 or > 65535) errors.Add($"Component '{component.Name}' has an invalid port.");
            else if (component.Port is int port && !ports.Add(port)) errors.Add($"Port {port} is assigned to more than one component.");
            if (!string.IsNullOrWhiteSpace(component.HealthCheckUrl) && (!Uri.TryCreate(component.HealthCheckUrl, UriKind.Absolute, out var health) || health.Scheme != Uri.UriSchemeHttps || (!health.IsDefaultPort && health.Port != 443) || (!health.IdnHost.Equals(project.Domain, StringComparison.OrdinalIgnoreCase) && !health.IdnHost.Equals(project.ApiSubdomain, StringComparison.OrdinalIgnoreCase) && !project.Domains.Any(domain => health.IdnHost.Equals(domain.HostName, StringComparison.OrdinalIgnoreCase))) || !string.IsNullOrEmpty(health.UserInfo)))
                errors.Add($"Component '{component.Name}' must use HTTPS on a domain assigned to the project.");
            if (!Enum.IsDefined(component.Technology)) errors.Add($"Component '{component.Name}' has an unsupported technology.");
            var supportedManagers = component.Technology switch { ComponentTechnology.React or ComponentTechnology.Node => new[] { "npm", "pnpm", "yarn" }, ComponentTechnology.NextJs => new[] { "npm" }, ComponentTechnology.Php => new[] { "composer" }, ComponentTechnology.AspNetCore => new[] { "dotnet" }, _ => Array.Empty<string>() };
            if (component.PackageManager is not null && !supportedManagers.Contains(component.PackageManager, StringComparer.OrdinalIgnoreCase)) errors.Add($"Component '{component.Name}' has an unsupported package manager.");
            if (component.PackageManagerVersion is not null && !VersionPattern.IsMatch(component.PackageManagerVersion)) errors.Add($"Component '{component.Name}' has an invalid package manager version.");
            if (!string.IsNullOrWhiteSpace(component.Route) && !Regex.IsMatch(component.Route, @"^/[A-Za-z0-9/_-]*$")) errors.Add($"Component '{component.Name}' has an invalid route.");
            if (component.Technology == ComponentTechnology.AspNetCore && string.IsNullOrWhiteSpace(component.ProjectFile)) errors.Add($"Component '{component.Name}' requires a .NET project file.");
            if (component.Technology == ComponentTechnology.Node && string.IsNullOrWhiteSpace(component.ProjectFile)) errors.Add($"Component '{component.Name}' requires a Node entrypoint file.");
            if (component.Technology == ComponentTechnology.Docker && string.IsNullOrWhiteSpace(component.ProjectFile)) errors.Add($"Component '{component.Name}' requires a Dockerfile path.");
            if (component.Technology is ComponentTechnology.AspNetCore or ComponentTechnology.Node or ComponentTechnology.Docker or ComponentTechnology.NextJs && component.Port is null) errors.Add($"Component '{component.Name}' requires a service port.");
        }
        return errors;
    }

    private static bool IsDomain(string value) => ProjectDomainRules.Normalize(value) is { } host && !host.StartsWith("*.", StringComparison.Ordinal);

    public static bool IsRepositoryUrl(string? value) =>
        value is { Length: <= 2048 } && Uri.TryCreate(value, UriKind.Absolute, out var repository)
        && repository.Scheme == Uri.UriSchemeHttps && repository.Host == "github.com"
        && string.IsNullOrEmpty(repository.UserInfo) && string.IsNullOrEmpty(repository.Query)
        && string.IsNullOrEmpty(repository.Fragment) && repository.AbsolutePath.Trim('/').Split('/').Length == 2;

    private static void CheckRelativePath(string? path, string label, List<string> errors, bool allowRepositoryRoot = false)
    {
        if (string.IsNullOrWhiteSpace(path)) { errors.Add($"{label} is required."); return; }
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Split('/').Any(segment => segment == ".." || (segment == "." && !(allowRepositoryRoot && normalized == "."))) || normalized.Contains(':') || normalized.Contains('\0') || normalized.Any(char.IsControl))
            errors.Add($"{label} must be a safe relative path without traversal segments.");
    }
}







using System.Text.Json;
using System.Text.RegularExpressions;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Web.Services;

public sealed record DetectedApplication(string Name, string Template, List<ComponentWizardInput> Components, string Note);

public static class RepositoryDetection
{
    private static bool Safe(string path) => path.Length <= 512 && !path.StartsWith('/') && !path.Contains('\\')
        && !path.Any(char.IsControl) && !path.Split('/').Any(segment => segment is "." or ".." or "node_modules" or "bin" or "obj" or ".git" or "vendor");
    private static string Folder(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : ".";
    private static string InFolder(string folder, string file) => folder == "." ? file : folder + "/" + file;
    public static bool IsDockerfile(string path)
    {
        var name = path.Split('/')[^1];
        return Safe(path) && !name.EndsWith(".dockerignore", StringComparison.OrdinalIgnoreCase)
            && (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Dockerfile.", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".Dockerfile", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsManifest(string path) => IsDockerfile(path) || Safe(path)
        && (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path.Split('/')[^1] == "package.json");

    public static List<DetectedApplication> Detect(IReadOnlyDictionary<string, string> manifests, IEnumerable<string> paths, bool dockerOnly = false)
    {
        var files = paths.Where(Safe).ToHashSet(StringComparer.Ordinal);
        HashSet<string>? dockerEntries = null;
        var result = new List<DetectedApplication>();
        foreach (var (path, content) in manifests.Where(pair => dockerOnly ? IsDockerfile(pair.Key) : IsManifest(pair.Key)).OrderBy(pair => pair.Key))
        {
            var folder = Folder(path);
            var component = new ComponentWizardInput { Name = "Application", SourceDirectory = folder, DeploymentDestination = "app", Route = "/" };
            string template;
            var note = "Suggested from repository files. Review paths before applying.";
            if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                if (!content.Contains("Microsoft.NET.Sdk.Web", StringComparison.Ordinal)) continue;
                template = "dotnet";
                component.Technology = ComponentTechnology.AspNetCore;
                component.ProjectFile = path;
                component.OutputDirectory = "publish";
            }
            else if (IsDockerfile(path))
            {
                if (!Regex.IsMatch(content, @"(?im)^[ \t]*FROM[ \t]+\S")) continue;
                template = "docker";
                component.Technology = ComponentTechnology.Docker;
                component.SourceDirectory = DockerContext(folder, content, dockerEntries ??= FilesAndFolders(files));
                component.ProjectFile = component.SourceDirectory == "." ? path : path[(component.SourceDirectory.Length + 1)..];
                component.OutputDirectory = ".";
                component.Port = DockerPort(content);
                note = "Review the build context and container port. The Dockerfile path is relative to the build context.";
            }
            else
            {
                JsonDocument package;
                try { package = JsonDocument.Parse(content); }
                catch (JsonException) { continue; }
                using (package)
                {
                    if (package.RootElement.ValueKind != JsonValueKind.Object) continue;
                    bool Has(string name) => new[] { "dependencies", "devDependencies" }.Any(group => package.RootElement.TryGetProperty(group, out var dependencies)
                        && dependencies.ValueKind == JsonValueKind.Object && dependencies.TryGetProperty(name, out _));
                    var nextJs = Has("next");
                    var react = Has("react") && !nextJs;
                    template = nextJs ? "nextjs" : react ? "react" : "node";
                    component.Technology = nextJs ? ComponentTechnology.NextJs : react ? ComponentTechnology.React : ComponentTechnology.Node;
                    component.PackageManager = files.Contains(InFolder(folder, "pnpm-lock.yaml")) ? "pnpm"
                        : files.Contains(InFolder(folder, "yarn.lock")) ? "yarn" : "npm";
                    component.OutputDirectory = nextJs ? ".next" : react ? (Has("react-scripts") ? "build" : "dist") : ".";
                    component.SpaFallback = react;
                    if (nextJs)
                    {
                        component.PackageManager = "npm";
                        note = "The generated Next.js container build uses npm. Confirm that the source folder has a package-lock.json.";
                    }
                    else if (!react)
                    {
                        var main = package.RootElement.TryGetProperty("main", out var entry) && entry.ValueKind == JsonValueKind.String ? entry.GetString() : null;
                        component.ProjectFile = main is not null && Regex.IsMatch(main, @"^(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_.-]+\.(js|mjs|cjs)$") ? main
                            : new[] { "server.js", "index.js", "app.js", "server.mjs" }.FirstOrDefault(name => files.Contains(InFolder(folder, name)));
                        note = "Confirm the Node entrypoint, build output and runtime dependencies. No repository code was executed.";
                    }
                }
            }
            result.Add(new($"{component.Technology} · {path}", template, [component], note));
        }
        if (dockerOnly) return result;

        foreach (var path in files.Where(path => path.Split('/').Last() == "index.html").Order())
        {
            var folder = Folder(path);
            if (result.Any(app => app.Components.Any(component => component.SourceDirectory == folder))) continue;
            if (result.Count >= 20) break;
            result.Add(new($"Static website · {folder}", "static", [new() { Name = "Website", Technology = ComponentTechnology.Static,
                SourceDirectory = folder, OutputDirectory = ".", DeploymentDestination = "app", Route = "/" }], "Confirm this is the publishable website folder, not a framework source template."));
        }
        var frontend = result.Where(app => app.Template == "react").ToArray();
        var backend = result.Where(app => app.Template == "dotnet").ToArray();
        if (frontend.Length == 1 && backend.Length == 1)
        {
            var front = frontend[0].Components[0];
            var back = backend[0].Components[0];
            result.Insert(0, new("React frontend + ASP.NET Core backend", "fullstack", [
                new() { Name = "Frontend", Technology = front.Technology, SourceDirectory = front.SourceDirectory,
                    OutputDirectory = front.OutputDirectory, PackageManager = front.PackageManager, DeploymentDestination = "web", Route = "/", SpaFallback = true },
                new() { Name = "API", Technology = back.Technology, SourceDirectory = back.SourceDirectory,
                    ProjectFile = back.ProjectFile, OutputDirectory = "publish", DeploymentDestination = "api", Route = "/api" }
            ], "Two applications were found. Confirm that they belong to this deployment."));
        }
        return result;
    }

    private static HashSet<string> FilesAndFolders(HashSet<string> files)
    {
        var entries = new HashSet<string>(files, StringComparer.Ordinal);
        foreach (var path in files)
            for (var folder = Folder(path); folder != "." && entries.Add(folder); folder = Folder(folder)) { }
        return entries;
    }

    private static string DockerContext(string directory, string content, HashSet<string> entries)
    {
        var sources = DockerCopySources(content).Distinct(StringComparer.Ordinal).Take(32).ToArray();
        if (sources.Length == 0) return directory;
        for (var candidate = directory; ; candidate = Folder(candidate))
        {
            if (sources.All(source => entries.Contains(InFolder(candidate, source)))) return candidate;
            if (candidate == ".") return directory;
        }
    }

    private static IEnumerable<string> DockerCopySources(string content)
    {
        content = content.Replace("\\\r\n", " ", StringComparison.Ordinal).Replace("\\\n", " ", StringComparison.Ordinal);
        foreach (Match instruction in Regex.Matches(content, @"(?im)^[ \t]*COPY[ \t]+([^\r\n]+)"))
        {
            var arguments = instruction.Groups[1].Value.Trim();
            // A COPY with options may refer to another stage or context.
            if (arguments.StartsWith("--", StringComparison.Ordinal)) continue;
            string[]? values;
            try
            {
                values = arguments.StartsWith('[') ? JsonSerializer.Deserialize<string[]>(arguments)
                    : arguments.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            }
            catch (JsonException) { continue; }
            if (values is not { Length: >= 2 }) continue;
            foreach (var value in values[..^1])
            {
                if (value is null) continue;
                var source = value.StartsWith("./", StringComparison.Ordinal) ? value[2..] : value;
                source = source.Trim('/');
                if (Safe(source) && Regex.IsMatch(source, @"\A[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*\z")) yield return source;
            }
        }
    }

    private static int? DockerPort(string content)
    {
        var finalStage = Regex.Split(content, @"(?im)^[ \t]*FROM[ \t]+")[^1];
        var exposures = Regex.Matches(finalStage, @"(?im)^[ \t]*EXPOSE[ \t]+([^\r\n]+)");
        if (exposures.Count != 1) return null;
        var port = Regex.Match(exposures[0].Groups[1].Value.Trim(), @"\A([0-9]{1,5})(?:/tcp)?\z", RegexOptions.IgnoreCase);
        return int.TryParse(port.Groups[1].Value, out var number) && number is >= 1 and <= 65535 ? number : null;
    }
}

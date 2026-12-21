using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed record AutoDeploySettings(string ActorUserId, string RepositoryUrl, string Branch, string LastObservedSha,
    DateTimeOffset? CheckedAt = null, string? Message = null);

// Reuse the encrypted project configuration store; no schema upgrade is required.
public sealed class ProjectDeploymentSettings(ApplicationDbContext db, DeploymentCredentialVault vault)
{
    public const string AutoKind = "deployment.auto";
    public const string RequiredKind = "app.environment.required";
    private const string DockerBuildArgumentsKind = "deployment.docker-args";
    private const string PublicBuildVariablesKind = "deployment.public-build-vars";

    public async Task<Dictionary<string, string>> ReadPublicBuildVariables(Guid projectId, CancellationToken ct) =>
        await Read<Dictionary<string, string>>(projectId, PublicBuildVariablesKind, ct) ?? [];

    public async Task SetPublicBuildVariables(Guid projectId, string? text, CancellationToken ct)
    {
        var variables = ParseVariables(text);
        if (variables.Keys.Any(key => !new[] { "NEXT_PUBLIC_", "VITE_", "PUBLIC_", "REACT_APP_" }
            .Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))))
            throw new ArgumentException("Build variables must use a public frontend prefix: NEXT_PUBLIC_, VITE_, PUBLIC_, or REACT_APP_.");
        await Write(projectId, PublicBuildVariablesKind, variables.Count == 0 ? null : variables, ct);
    }

    public async Task<T?> Read<T>(Guid projectId, string kind, CancellationToken ct)
    {
        var row = await db.DeploymentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Kind == kind, ct);
        return row is null ? default : JsonSerializer.Deserialize<T>(vault.Reveal(row));
    }

    public async Task Write<T>(Guid projectId, string kind, T? value, CancellationToken ct)
    {
        var row = await db.DeploymentCredentials.SingleOrDefaultAsync(x => x.ProjectId == projectId && x.Kind == kind, ct);
        if (value is null) { if (row is not null) db.DeploymentCredentials.Remove(row); return; }
        var encrypted = vault.Protect(projectId, kind, JsonSerializer.Serialize(value));
        if (row is null) db.DeploymentCredentials.Add(encrypted);
        else
        {
            row.KeyId = encrypted.KeyId; row.Ciphertext = encrypted.Ciphertext;
            row.Nonce = encrypted.Nonce; row.AuthenticationTag = encrypted.AuthenticationTag;
            row.RotatedAt = DateTimeOffset.UtcNow;
        }
    }

    public async Task<Dictionary<Guid, Dictionary<string, string>>> ReadDockerBuildArguments(DeploymentProject project, CancellationToken ct) =>
        project.Components.Any(component => component.Technology == ComponentTechnology.Docker)
            ? await Read<Dictionary<Guid, Dictionary<string, string>>>(project.Id, DockerBuildArgumentsKind, ct) ?? []
            : [];

    public async Task SetDockerBuildArguments(DeploymentProject project, Guid componentId, string? text, CancellationToken ct)
    {
        var arguments = ParseVariables(text);
        var settings = await ReadDockerBuildArguments(project, ct);
        if (arguments.Count == 0) settings.Remove(componentId);
        else settings[componentId] = arguments;
        await Write(project.Id, DockerBuildArgumentsKind, settings.Count == 0 ? null : settings, ct);
    }

    internal static Dictionary<string, string> ParseVariables(string? text, Dictionary<string, string>? previous = null)
    {
        var variables = previous is null ? new(StringComparer.Ordinal) : new Dictionary<string, string>(previous, StringComparer.Ordinal);
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('#')) continue;
            var split = line.IndexOf('=');
            if (split < 1 || !Regex.IsMatch(line[..split], @"\A[A-Za-z_][A-Za-z0-9_]{0,127}\z") ||
                line[(split + 1)..].Any(char.IsControl) || line.Length > 8192)
                throw new ArgumentException("Enter environment variables and build arguments as KEY=value, one per line.");
            variables[line[..split]] = line[(split + 1)..];
        }
        if (variables.Count > 100 || variables.Sum(pair => pair.Key.Length + pair.Value.Length) > 24000)
            throw new ArgumentException("Use at most 100 variables and 24,000 characters per service.");
        return variables;
    }

    public async Task<List<string>> MissingVariables(Guid projectId, CancellationToken ct)
    {
        var required = await Read<string[]>(projectId, RequiredKind, ct) ?? [];
        var values = await Read<Dictionary<string, string>>(projectId, "app.environment", ct) ?? new();
        return MissingVariables(required, values);
    }

    public static List<string> MissingVariables(IEnumerable<string> required, IReadOnlyDictionary<string, string> values) =>
        required.Where(key => !values.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).Order().ToList();

    public static string[] ParseNames(string? text)
    {
        var names = (text ?? "").Split(['\r', '\n', ',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length > 200 || names.Any(name => !Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]{0,127}$")))
            throw new ArgumentException("Use at most 200 variable names containing letters, digits and underscores, starting with a letter or underscore.");
        return names;
    }

    public static bool ShouldQueue(AutoDeploySettings settings, DeploymentProject project, string head, bool pending, bool alreadyAttempted) =>
        settings.RepositoryUrl == project.RepositoryUrl && settings.Branch == project.Branch
        && !pending && !alreadyAttempted && settings.LastObservedSha != head;
}

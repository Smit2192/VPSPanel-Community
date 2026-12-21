using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Web.Services;

public sealed record ManagedComposeImage(Guid Id, string RepositoryUrl, string Branch, string SourceDirectory, string Dockerfile,
    string Domain, int HostPort, int ContainerPort, string ReadinessPath, string? ReadinessStatus,
    Dictionary<string, string> Environment, Dictionary<string, string> BuildArguments, string? BuildTarget = null,
    string[]? Command = null, string[]? Entrypoint = null);

public sealed record ManagedComposeTask(string[]? Command, string[]? Entrypoint, Dictionary<string, string> Environment);
public sealed record ManagedComposeDatabase(string Name, string? BootstrapSqlPath, string AdminPassword, string AppPassword, string DeployPassword);
public sealed record ManagedComposeProfile(Guid Id, string Name, bool Https, ManagedComposeImage Api, ManagedComposeImage Web,
    ManagedComposeDatabase? Database, string? UploadsPath, string? LogsPath, int? VolumeOwner, ManagedComposeTask? Migration,
    ManagedComposeTask? Setup, string SigningKey, string MasterKey)
{
    public string Key => "compose-" + Id.ToString("N");

    public DeploymentProject BuildProject(ManagedComposeImage image, string service) => new()
    {
        Id = image.Id, Name = Name + " " + service, Key = Key + "-" + service, Domain = image.Domain,
        RepositoryUrl = image.RepositoryUrl, Branch = image.Branch,
        Components = [new DeploymentComponent
        {
            Name = service, Technology = ComponentTechnology.Docker, SourceDirectory = image.SourceDirectory,
            ProjectFile = image.Dockerfile, OutputDirectory = ".", DeploymentDestination = "app", Port = image.ContainerPort
        }]
    };
}

public sealed record ManagedComposeJob(Guid Id, Guid ProfileId, string Actor, Guid ApiArtifact, Guid WebArtifact,
    DateTimeOffset StartedAt, string State = "Queued", string? ApiSha = null, string? WebSha = null, string? Message = null);

public sealed class ManagedComposeSettings(ApplicationDbContext db, DeploymentCredentialVault vault)
{
    public const string ProfileKind = "compose.ui.profile";
    public const string PendingKind = "compose.ui.pending";
    public const string ResultKind = "compose.ui.result";

    public async Task<List<T>> List<T>(string kind, CancellationToken ct) =>
        (await db.DeploymentCredentials.AsNoTracking().Where(row => row.Kind == kind).OrderBy(row => row.CreatedAt).ToListAsync(ct))
            .Select(row => JsonSerializer.Deserialize<T>(vault.Reveal(row)) ?? throw new InvalidOperationException("Compose configuration is unavailable."))
            .ToList();

    public static ManagedComposeProfile Parse(ManagedComposeInput input, ManagedComposeProfile? previous)
    {
        static string RandomPassword() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var api = Image(input.Api, previous?.Api);
        var web = Image(input.Web, previous?.Web);
        if (api.Domain == web.Domain || api.HostPort == web.HostPort)
            throw new ArgumentException("Choose a distinct domain and VPS port for each service.");
        var name = Optional(input.DatabaseName);
        var bootstrap = Optional(input.BootstrapSqlPath);
        if (name is not null && !Regex.IsMatch(name, @"\A[a-z][a-z0-9_]{0,29}\z"))
            throw new ArgumentException("Use a PostgreSQL database name starting with a lowercase letter.");
        if (name is "postgres" or "template0" or "template1" || name?.StartsWith("pg_", StringComparison.Ordinal) == true)
            throw new ArgumentException("Choose an application database name.");
        if (previous is not null && name != previous.Database?.Name)
            throw new ArgumentException("The database name identifies the persistent database for this stack. Create a separate stack for a different database.");
        if (bootstrap is not null && (name is null || !RelativePath(bootstrap) || !bootstrap.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A bootstrap SQL path requires a managed database and must be relative to the API repository.");
        var database = name is null ? null : previous?.Database is { } existing
            ? existing with { BootstrapSqlPath = bootstrap }
            : new ManagedComposeDatabase(name, bootstrap, RandomPassword(), RandomPassword(), RandomPassword());
        var uploads = ContainerDirectory(input.UploadsPath);
        var logs = ContainerDirectory(input.LogsPath);
        if (uploads is not null && (uploads == logs || logs?.StartsWith(uploads + "/", StringComparison.Ordinal) == true ||
            logs is not null && uploads.StartsWith(logs + "/", StringComparison.Ordinal)))
            throw new ArgumentException("Choose separate container directories for uploads and logs.");
        var migration = TaskDefinition(input.MigrationCommand, input.MigrationEntrypoint, input.MigrationEnvironment, previous?.Migration);
        var setup = TaskDefinition(input.SetupCommand, input.SetupEntrypoint, input.SetupEnvironment, previous?.Setup);
        return new(previous?.Id ?? Guid.NewGuid(), input.Name.Trim(), input.Https, api, web, database, uploads, logs,
            input.VolumeOwner, migration, setup, previous?.SigningKey ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            previous?.MasterKey ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    private static ManagedComposeImage Image(ComposeImageInput input, ManagedComposeImage? previous)
    {
        var domain = ProjectDomainRules.Normalize(input.Domain);
        var target = Optional(input.BuildTarget);
        if (domain is null || domain.StartsWith("*.", StringComparison.Ordinal) || !ProjectConfigurationValidator.IsRepositoryUrl(input.RepositoryUrl) ||
            !ProjectConfigurationValidator.IsBranchName(input.Branch) || !RelativePath(input.SourceDirectory, true) || !RelativePath(input.Dockerfile) ||
            !Regex.IsMatch(input.ReadinessPath, @"\A/[A-Za-z0-9._/-]{0,199}\z") ||
            target is not null && !Regex.IsMatch(target, @"\A[A-Za-z0-9_.-]{1,80}\z"))
            throw new ArgumentException("Each image needs a GitHub repository, valid branch, relative build paths, a domain, and a readiness path starting with /.");
        return new(previous?.Id ?? Guid.NewGuid(), input.RepositoryUrl, input.Branch, input.SourceDirectory, input.Dockerfile, domain,
            input.HostPort, input.ContainerPort, input.ReadinessPath, Optional(input.ReadinessStatus),
            ProjectDeploymentSettings.ParseVariables(input.Environment, previous?.Environment),
            ProjectDeploymentSettings.ParseVariables(input.BuildArguments), target, Arguments(input.Command), Arguments(input.Entrypoint));
    }

    private static ManagedComposeTask? TaskDefinition(string? command, string? entrypoint, string? environment, ManagedComposeTask? previous)
    {
        var args = Arguments(command);
        var entry = Arguments(entrypoint);
        return args is null && entry is null ? null : new(args, entry, ProjectDeploymentSettings.ParseVariables(environment, previous?.Environment));
    }

    private static string[]? Arguments(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var args = JsonSerializer.Deserialize<string[]>(text);
            if (args is { Length: > 0 and <= 32 } && args.All(arg => arg is { Length: <= 512 } && !arg.Any(char.IsControl)))
                return args;
        }
        catch (JsonException) { }
        throw new ArgumentException("Enter a Compose command or entrypoint as a JSON array of arguments.");
    }

    private static string? ContainerDirectory(string? value) => Optional(value) is { } path
        ? path.StartsWith('/') && RelativePath(path[1..])
            ? path : throw new ArgumentException("Use an absolute container directory such as /app/files.")
        : null;

    private static bool RelativePath(string path, bool rootAllowed = false) => rootAllowed && path == "." ||
        Regex.IsMatch(path, @"\A[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*\z") && !path.Split('/').Any(part => part is "." or "..");

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

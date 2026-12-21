using System.Security.Cryptography;
using System.Text.RegularExpressions;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed record ProjectDatabaseLink(string Engine, string DatabaseName, string? Username, string? Password, string State, bool Managed,
    string AccessMode = "LocalOnly", string? AllowedIp = null);

public sealed class ProjectDatabaseProvisioning(ApplicationDbContext db, IProvisioningHelperClient helper, ProjectDeploymentSettings settings)
{
    public const string LinksKind = "database.links";

    public static bool Supports(string? engine) => engine is "MSSQL" or "PostgreSQL" or "MySQL";

    public static bool ValidDatabaseName(string name) =>
        Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_]{2,59}$") &&
        !name.StartsWith("pg_", StringComparison.OrdinalIgnoreCase) &&
        !new[] { "postgres", "mysql", "master", "model", "msdb", "tempdb", "information_schema" }.Contains(name, StringComparer.OrdinalIgnoreCase);

    public async Task<string?> CheckAvailable(string engine, string? name, string? mssqlAdminPassword, CancellationToken ct)
    {
        try
        {
            var inventory = await helper.DatabaseInventoryAsync(new DatabaseInventoryRequest(Guid.NewGuid(), mssqlAdminPassword), ct);
            if (inventory.Engines?.FirstOrDefault(item => item.Engine == engine) is not { Running: true } state)
                return "Install and start the selected database engine in Databases first.";
            if (state.SafeMessage is not null) return state.SafeMessage;
            return name is not null && state.Databases.Contains(name, StringComparer.OrdinalIgnoreCase)
                ? "That database name is already in use on this engine."
                : null;
        }
        catch (HelperInvocationException)
        {
            return "The VPS database helper is unavailable.";
        }
    }

    public async Task<(bool Succeeded, string Message)> Create(DeploymentProject project, string engine, string? databaseName,
        string? mssqlAdminPassword, string? actor, CancellationToken ct)
    {
        var id = project.Id;
        var links = await settings.Read<List<ProjectDatabaseLink>>(id, LinksKind, ct) ?? [];
        if (links.Any(link => link.Engine == engine && link.Managed))
            return (false, "This project already has a managed database for that engine.");
        var key = project.RuntimeKey ?? project.Key;
        var identifier = key.Replace('-', '_');
        var suffix = id.ToString("N")[..8];
        var name = databaseName ?? $"vp_{identifier[..Math.Min(35, identifier.Length)]}_{suffix}";
        if (engine == "PostgreSQL") name = name.ToLowerInvariant();
        var username = $"vp_{identifier[..Math.Min(15, identifier.Length)]}_{suffix}_app";
        var password = "Db!9" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
        links.Add(new ProjectDatabaseLink(engine, name, username, password, "Creating", true));
        await settings.Write(id, LinksKind, links, ct);
        await db.SaveChangesAsync(ct);
        ProjectDatabaseCreateResult result;
        try
        {
            result = await helper.CreateProjectDatabaseAsync(new ProjectDatabaseCreateRequest(Guid.NewGuid(), id, key, engine, password, name, mssqlAdminPassword), ct);
        }
        catch (HelperInvocationException)
        {
            result = new(false, "Database creation failed", "helper-unavailable", "The database helper could not be reached. Inspect the VPS before retrying.", null, null, null);
        }
        var ready = result.Succeeded && result.DatabaseName == name && result.Username == username;
        links[^1] = links[^1] with { State = ready ? "Ready" : "Needs review" };
        await settings.Write(id, LinksKind, links, ct);
        db.AuditLogs.Add(new AuditLog { ActorUserId = actor, Action = "Project.DatabaseCreateRequested",
            EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = $"Requested {engine} database {name}; state: {links[^1].State}." });
        await db.SaveChangesAsync(ct);
        return ready
            ? (true, "Project database created. Show its connection string in Databases to configure your application.")
            : (false, result.SafeMessage ?? "Database creation needs operator review.");
    }
}

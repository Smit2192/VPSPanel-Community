using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Security.Cryptography;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

public sealed record ProjectDatabasesView(Guid ProjectId, string ProjectName, IReadOnlyList<DatabaseEngineInventory> Engines,
    IReadOnlyList<ProjectDatabaseLink> Links, string? Error, string? RevealedPassword = null, string? RevealedDatabase = null);
public sealed record GlobalDatabaseProject(Guid Id, string Name);
public sealed record GlobalDatabaseEntry(Guid ProjectId, string ProjectName, ProjectDatabaseLink Link);
public sealed record StandaloneDatabaseLink(Guid Id, ProjectDatabaseLink Link);
public sealed record GlobalDatabasesView(IReadOnlyList<DatabaseEngineInventory> Engines, IReadOnlyList<GlobalDatabaseProject> Projects,
    IReadOnlyList<GlobalDatabaseEntry> Managed, string? Error, string? ConnectionString = null);

[Authorize(Roles = "Administrators"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProjectDatabasesController(ApplicationDbContext db, IProvisioningHelperClient helper, ProjectDeploymentSettings settings, ProjectDatabaseProvisioning provisioning) : Controller
{
    private const string LinksKind = ProjectDatabaseProvisioning.LinksKind;
    private const string StandaloneKind = "database.global.links";
    [HttpGet("/Databases")]
    public Task<IActionResult> Global(CancellationToken cancellationToken) => GlobalInventory(null, null, cancellationToken);

    [HttpPost("/Databases/Inspect"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public Task<IActionResult> InspectGlobal(string mssqlAdminPassword, CancellationToken cancellationToken)
        => GlobalInventory(mssqlAdminPassword, null, cancellationToken);

    [HttpPost("/Databases/Setup"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> SetupGlobal(string engine, bool acceptEula, CancellationToken cancellationToken)
    {
        if (engine is not ("MSSQL" or "PostgreSQL" or "MySQL")) return BadRequest();
        try
        {
            var result = await helper.SetupDatabaseAsync(new DatabaseSetupRequest(Guid.NewGuid(), engine, acceptEula), cancellationToken);
            TempData[result.Succeeded ? "Success" : "Error"] = result.SafeMessage ?? "Database setup could not start.";
            db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Database.SetupRequested",
                EntityType = "DatabaseEngine", EntityId = engine, SafeDetails = $"Requested local {engine} setup." });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException) { TempData["Error"] = "The database setup helper is unavailable."; }
        return RedirectToAction(nameof(Global));
    }

    [HttpPost("/Databases/Create"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public Task<IActionResult> CreateGlobal(Guid? projectId, string engine, string? databaseName, string? mssqlAdminPassword, CancellationToken cancellationToken)
        => projectId is { } id && id != Guid.Empty
            ? Create(id, engine, databaseName, mssqlAdminPassword, cancellationToken)
            : CreateStandalone(engine, databaseName, mssqlAdminPassword, cancellationToken);

    [HttpPost("/Databases/Reveal"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> RevealGlobal(Guid projectId, string engine, string databaseName, CancellationToken cancellationToken)
    {
        var standalone = await settings.Read<List<StandaloneDatabaseLink>>(Guid.Empty, StandaloneKind, cancellationToken) ?? [];
        var serverLink = standalone.FirstOrDefault(item => item.Id == projectId);
        if (serverLink is null && !await db.Projects.AnyAsync(item => item.Id == projectId, cancellationToken)) return NotFound();
        var links = serverLink is null
            ? await settings.Read<List<ProjectDatabaseLink>>(projectId, LinksKind, cancellationToken) ?? []
            : [serverLink.Link];
        var link = links.FirstOrDefault(item => item.Engine == engine && ManagedName(item).Equals(databaseName, StringComparison.Ordinal) && item.Managed && item.State == "Ready");
        if (link?.Username is null || link.Password is null) return NotFound();
        var host = link.AccessMode == "LocalOnly" ? "127.0.0.1" : Request.Host.Host;
        if (host.Contains(':') && !host.StartsWith('[')) host = "[" + host + "]";
        var connection = engine switch
        {
            "MSSQL" => $"Server={host},1433;Database={link.DatabaseName};User Id={link.Username};Password={link.Password};Encrypt=True;TrustServerCertificate=True",
            "PostgreSQL" => $"Host={host};Port=5432;Database={ManagedName(link)};Username={link.Username};Password={link.Password};SSL Mode=Require",
            "MySQL" => $"Server={host};Port=3306;Database={link.DatabaseName};User={link.Username};Password={link.Password};SslMode=Required",
            _ => throw new InvalidOperationException("Unknown database engine.")
        };
        return await GlobalInventory(null, connection, cancellationToken);
    }

    [HttpPost("/Databases/Access"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> ConfigureAccessGlobal(Guid projectId, string engine, string databaseName,
        string accessMode, string? allowedIp, bool confirmAnywhere, CancellationToken cancellationToken)
    {
        if (accessMode is not ("LocalOnly" or "FixedIp" or "Anywhere") || accessMode == "Anywhere" && !confirmAnywhere)
            return BadRequest("Confirm the remote access scope.");
        var standalone = await settings.Read<List<StandaloneDatabaseLink>>(Guid.Empty, StandaloneKind, cancellationToken) ?? [];
        var serverIndex = standalone.FindIndex(item => item.Id == projectId);
        var project = serverIndex < 0 ? await db.Projects.AsNoTracking().Where(item => item.Id == projectId)
            .Select(item => new { item.Id, item.Key }).SingleOrDefaultAsync(cancellationToken) : null;
        if (serverIndex < 0 && project is null) return NotFound();
        var links = serverIndex < 0
            ? await settings.Read<List<ProjectDatabaseLink>>(projectId, LinksKind, cancellationToken) ?? []
            : [standalone[serverIndex].Link];
        var index = links.FindIndex(item => item.Engine == engine && ManagedName(item).Equals(databaseName, StringComparison.Ordinal) && item.Managed && item.State == "Ready");
        if (index < 0 || links[index].Username is null || links[index].Password is null) return NotFound();
        ProvisioningResult result;
        try
        {
            result = await helper.ConfigureDatabaseAccessAsync(new ProjectDatabaseAccessRequest(Guid.NewGuid(), projectId,
                project?.Key ?? "serverdb", engine, ManagedName(links[index]), links[index].Username!, links[index].Password!, accessMode, allowedIp), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException) { result = new(false, "Database access update failed", "helper-unavailable", "The database helper is unavailable."); }
        if (result.Succeeded)
        {
            links[index] = links[index] with { DatabaseName = ManagedName(links[index]), AccessMode = accessMode, AllowedIp = accessMode == "FixedIp" ? allowedIp : null };
            if (serverIndex < 0) await settings.Write(projectId, LinksKind, links, cancellationToken);
            else
            {
                standalone[serverIndex] = standalone[serverIndex] with { Link = links[index] };
                await settings.Write(Guid.Empty, StandaloneKind, standalone, cancellationToken);
            }
            db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Project.DatabaseAccessChanged",
                EntityType = "DeploymentProject", EntityId = projectId.ToString(), SafeDetails = $"Updated {engine} database {databaseName} access to {accessMode}." });
            await db.SaveChangesAsync(cancellationToken);
        }
        TempData[result.Succeeded ? "Success" : "Error"] = result.SafeMessage ?? "Database access could not be updated.";
        return RedirectToAction(nameof(Global));
    }
    [HttpGet("/Projects/{id:guid}/Databases")]
    public IActionResult Index(Guid id) => RedirectToAction(nameof(Global));

    [HttpPost("/Projects/{id:guid}/Databases/Inspect"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public Task<IActionResult> Inspect(Guid id, string? mssqlAdminPassword, CancellationToken cancellationToken) => Inventory(id, mssqlAdminPassword, cancellationToken);

    [HttpPost("/Projects/{id:guid}/Databases/Setup"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Setup(Guid id, string engine, bool acceptEula, CancellationToken cancellationToken)
    {
        if (engine is not ("MSSQL" or "PostgreSQL" or "MySQL")) return BadRequest();
        if (!await db.Projects.AnyAsync(item => item.Id == id, cancellationToken)) return NotFound();
        try
        {
            var result = await helper.SetupDatabaseAsync(new DatabaseSetupRequest(Guid.NewGuid(), engine, acceptEula), cancellationToken);
            if (!result.Succeeded) TempData["Error"] = result.SafeMessage ?? "Database setup could not start.";
            else
            {
                db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Database.SetupRequested",
                    EntityType = "DatabaseEngine", EntityId = engine, SafeDetails = $"Requested local {engine} setup." });
                await db.SaveChangesAsync(cancellationToken);
                TempData["Notice"] = result.SafeMessage;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException) { TempData["Error"] = "The database setup helper is unavailable."; }
        return RedirectToAction(nameof(Global));
    }

    private async Task<IActionResult> CreateStandalone(string engine, string? databaseName, string? mssqlAdminPassword, CancellationToken cancellationToken)
    {
        if (engine is not ("MSSQL" or "PostgreSQL" or "MySQL")) return BadRequest();
        var id = Guid.NewGuid();
        var name = string.IsNullOrWhiteSpace(databaseName) ? "db_" + id.ToString("N")[..16] : databaseName.Trim();
        if (engine == "PostgreSQL") name = name.ToLowerInvariant();
        if (!ProjectDatabaseProvisioning.ValidDatabaseName(name))
        { TempData["Error"] = "Enter a database name with 3–60 letters, numbers, or underscores; start with a letter."; return RedirectToAction(nameof(Global)); }
        var inventory = await helper.DatabaseInventoryAsync(new DatabaseInventoryRequest(Guid.NewGuid(), mssqlAdminPassword), cancellationToken);
        if (inventory.Engines?.FirstOrDefault(item => item.Engine == engine)?.Running != true)
        { TempData["Error"] = "Install and start the database engine first."; return RedirectToAction(nameof(Global)); }
        var links = await settings.Read<List<StandaloneDatabaseLink>>(Guid.Empty, StandaloneKind, cancellationToken) ?? [];
        if (links.Any(item => item.Link.Engine == engine && item.Link.DatabaseName.Equals(name, StringComparison.OrdinalIgnoreCase)))
        { TempData["Error"] = "That database is already managed."; return RedirectToAction(nameof(Global)); }
        var username = "vp_serverdb_" + id.ToString("N")[..8] + "_app";
        var password = "Db!9" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
        links.Add(new(id, new(engine, name, username, password, "Creating", true)));
        await settings.Write(Guid.Empty, StandaloneKind, links, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        ProjectDatabaseCreateResult result;
        try { result = await helper.CreateProjectDatabaseAsync(new ProjectDatabaseCreateRequest(Guid.NewGuid(), id, "serverdb", engine, password, name, mssqlAdminPassword), cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException) { result = new(false, "Database creation failed", "helper-unavailable", "The database helper could not be reached. Inspect the VPS before retrying.", null, null, null); }
        var state = result.Succeeded && result.DatabaseName == name && result.Username == username ? "Ready" : "Needs review";
        links[^1] = links[^1] with { Link = links[^1].Link with { State = state } };
        await settings.Write(Guid.Empty, StandaloneKind, links, cancellationToken);
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Database.CreateRequested",
            EntityType = "Database", EntityId = id.ToString(), SafeDetails = $"Requested standalone {engine} database {name}; state: {state}." });
        await db.SaveChangesAsync(cancellationToken);
        TempData[state == "Ready" ? "Success" : "Error"] = state == "Ready" ? "Server database created. Show its connection string to configure an application." : result.SafeMessage ?? "Database creation needs operator review.";
        return RedirectToAction(nameof(Global));
    }

    [HttpPost("/Projects/{id:guid}/Databases/Create"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Create(Guid id, string engine, string? databaseName, string? mssqlAdminPassword, CancellationToken cancellationToken)
    {
        if (engine is not ("MSSQL" or "PostgreSQL" or "MySQL")) return BadRequest();
        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (project is null) return NotFound();
        var name = string.IsNullOrWhiteSpace(databaseName) ? null : databaseName.Trim();
        if (name is not null && !ProjectDatabaseProvisioning.ValidDatabaseName(name))
        {
            TempData["Error"] = "Enter a database name with 3?60 letters, numbers, or underscores, starting with a letter.";
            return RedirectToAction(nameof(Global));
        }
        var problem = await provisioning.CheckAvailable(engine, name, mssqlAdminPassword, cancellationToken);
        if (problem is not null)
        {
            TempData["Error"] = problem;
            return RedirectToAction(nameof(Global));
        }
        var result = await provisioning.Create(project, engine, name, mssqlAdminPassword, User.FindFirstValue(ClaimTypes.NameIdentifier), cancellationToken);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Global));
    }

    [HttpPost("/Projects/{id:guid}/Databases/Link"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Link(Guid id, string engine, string databaseName, string? mssqlAdminPassword, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(item => item.Id == id, cancellationToken)) return NotFound();
        var inventory = await helper.DatabaseInventoryAsync(new DatabaseInventoryRequest(Guid.NewGuid(), mssqlAdminPassword), cancellationToken);
        if (inventory.Engines?.FirstOrDefault(item => item.Engine == engine)?.Databases.Contains(databaseName, StringComparer.Ordinal) != true)
            return BadRequest("The database is not in the current local inventory.");
        var links = await settings.Read<List<ProjectDatabaseLink>>(id, LinksKind, cancellationToken) ?? [];
        if (!links.Any(link => link.Engine == engine && link.DatabaseName == databaseName))
        {
            links.Add(new ProjectDatabaseLink(engine, databaseName, null, null, "Linked", false));
            await settings.Write(id, LinksKind, links, cancellationToken);
            db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier), Action = "Project.DatabaseLinked",
                EntityType = "DeploymentProject", EntityId = id.ToString(), SafeDetails = $"Linked existing {engine} database {databaseName}." });
            await db.SaveChangesAsync(cancellationToken);
        }
        TempData["Success"] = "Existing database linked to this project. Supply its application credentials through Environment settings.";
        return RedirectToAction(nameof(Index), new { id });
    }

    [HttpPost("/Projects/{id:guid}/Databases/Reveal"), ValidateAntiForgeryToken, EnableRateLimiting("backup-operations")]
    public async Task<IActionResult> Reveal(Guid id, string engine, string databaseName, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().Where(item => item.Id == id).Select(item => new { item.Id, item.Name }).SingleOrDefaultAsync(cancellationToken);
        if (project is null) return NotFound();
        var links = await settings.Read<List<ProjectDatabaseLink>>(id, LinksKind, cancellationToken) ?? [];
        var link = links.FirstOrDefault(item => item.Engine == engine && ManagedName(item).Equals(databaseName, StringComparison.Ordinal) && item.Managed && item.State == "Ready");
        if (link is null) return NotFound();
        return View("Index", new ProjectDatabasesView(id, project.Name, [], links, null, link.Password, ManagedName(link)));
    }

    private async Task<IActionResult> Inventory(Guid id, string? mssqlAdminPassword, CancellationToken cancellationToken)
    {
        var project = await db.Projects.AsNoTracking().Where(item => item.Id == id).Select(item => new { item.Id, item.Name }).SingleOrDefaultAsync(cancellationToken);
        if (project is null) return NotFound();
        DatabaseInventoryResult result;
        try { result = await helper.DatabaseInventoryAsync(new DatabaseInventoryRequest(Guid.NewGuid(), mssqlAdminPassword), cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException)
        { result = new(false, "Database inventory unavailable", "helper-unavailable", "Database inspection is available on a configured Linux VPS.", null); }
        var links = await settings.Read<List<ProjectDatabaseLink>>(id, LinksKind, cancellationToken) ?? [];
        return View("Index", new ProjectDatabasesView(id, project.Name, result.Engines ?? [], links, result.Succeeded ? null : result.SafeMessage));
    }

    private async Task<IActionResult> GlobalInventory(string? mssqlAdminPassword, string? connectionString, CancellationToken cancellationToken)
    {
        DatabaseInventoryResult result;
        try { result = await helper.DatabaseInventoryAsync(new DatabaseInventoryRequest(Guid.NewGuid(), mssqlAdminPassword), cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HelperInvocationException)
        { result = new(false, "Database inventory unavailable", "helper-unavailable", "Database inspection is available on a configured Linux VPS.", null); }
        var projects = await db.Projects.AsNoTracking().OrderBy(item => item.Name).Select(item => new GlobalDatabaseProject(item.Id, item.Name)).ToListAsync(cancellationToken);
        var managed = new List<GlobalDatabaseEntry>();
        foreach (var project in projects)
        {
            var links = await settings.Read<List<ProjectDatabaseLink>>(project.Id, LinksKind, cancellationToken) ?? [];
            managed.AddRange(links.Where(item => item.Managed).Select(item => new GlobalDatabaseEntry(project.Id, project.Name, item with { DatabaseName = ManagedName(item) })));
        }
        var standalone = await settings.Read<List<StandaloneDatabaseLink>>(Guid.Empty, StandaloneKind, cancellationToken) ?? [];
        managed.AddRange(standalone.Select(item => new GlobalDatabaseEntry(item.Id, "Server", item.Link with { DatabaseName = ManagedName(item.Link) })));
        return View("Global", new GlobalDatabasesView(result.Engines ?? [], projects, managed, result.Succeeded ? null : result.SafeMessage, connectionString));
    }

    private static string ManagedName(ProjectDatabaseLink link) =>
        link.Engine == "PostgreSQL" && link.Managed ? link.DatabaseName.ToLowerInvariant() : link.DatabaseName;

}

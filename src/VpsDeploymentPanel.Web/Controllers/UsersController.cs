using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class UsersController(ApplicationDbContext db, UserManager<IdentityUser> users) : Controller
{
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var accounts = await users.Users.AsNoTracking().OrderBy(user => user.Email).ToListAsync(cancellationToken);
        var administrators = (await users.GetUsersInRoleAsync("Administrators")).Select(user => user.Id).ToHashSet();
        var grants = await db.UserClaims.AsNoTracking().Where(claim => claim.ClaimType == ProjectAccess.ClaimType).ToListAsync(cancellationToken);
        return View(accounts.Select(user => new PanelUserRow(user.Id, user.Email ?? user.UserName ?? user.Id,
            administrators.Contains(user.Id), user.LockoutEnd is null || user.LockoutEnd <= DateTimeOffset.UtcNow,
            grants.Count(claim => claim.UserId == user.Id))).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken cancellationToken) =>
        View("Edit", await Populate(new UserAccessInput(), cancellationToken));

    [HttpPost]
    public Task<IActionResult> Create(UserAccessInput input, CancellationToken cancellationToken) => Save(null, input, cancellationToken);

    [HttpGet]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        ViewBag.UserId = id;
        return View(await Populate(new UserAccessInput
        {
            Email = user.Email ?? string.Empty,
            FullAccess = await users.IsInRoleAsync(user, "Administrators"),
            Enabled = !await users.IsLockedOutAsync(user),
            ProjectIds = ProjectAccess.ParseProjectIds((await users.GetClaimsAsync(user))
                .Where(claim => claim.Type == ProjectAccess.ClaimType).Select(claim => claim.Value)).ToList()
        }, cancellationToken));
    }

    [HttpPost]
    public Task<IActionResult> Edit(string id, UserAccessInput input, CancellationToken cancellationToken) => Save(id, input, cancellationToken);

    private async Task<UserAccessInput> Populate(UserAccessInput input, CancellationToken cancellationToken)
    {
        input.Password = null;
        input.AvailableProjects = await db.Projects.AsNoTracking().OrderBy(project => project.Name).ToListAsync(cancellationToken);
        return input;
    }

    private async Task<IActionResult> Save(string? id, UserAccessInput input, CancellationToken cancellationToken)
    {
        ViewBag.UserId = id;
        if (id == User.FindFirstValue(ClaimTypes.NameIdentifier))
            ModelState.AddModelError(string.Empty, "Ask another administrator to change your account. You cannot change your own access here.");
        if (id is null && string.IsNullOrEmpty(input.Password))
            ModelState.AddModelError(nameof(input.Password), "An initial password is required.");
        input.ProjectIds = input.ProjectIds.Distinct().ToList();
        if (input.ProjectIds.Count > 500 || await db.Projects.CountAsync(project => input.ProjectIds.Contains(project.Id), cancellationToken) != input.ProjectIds.Count)
            ModelState.AddModelError(nameof(input.ProjectIds), "Select existing projects only (up to 500).");
        if (!ModelState.IsValid) return View("Edit", await Populate(input, cancellationToken));

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var user = id is null ? new IdentityUser { UserName = input.Email.Trim(), Email = input.Email.Trim(), EmailConfirmed = true } : await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        // Email changes are intentionally separate from access management.
        if (id is not null && !string.Equals(user.Email, input.Email.Trim(), StringComparison.OrdinalIgnoreCase))
            return BadRequest("The account email cannot be changed here.");
        var wasAdmin = id is not null && await users.IsInRoleAsync(user, "Administrators");
        if (wasAdmin && (!input.FullAccess || !input.Enabled))
        {
            var admins = await users.GetUsersInRoleAsync("Administrators");
            if (!admins.Any(admin => admin.Id != user.Id && (admin.LockoutEnd is null || admin.LockoutEnd <= DateTimeOffset.UtcNow)))
                ModelState.AddModelError(string.Empty, "At least one enabled administrator must remain.");
        }
        if (!ModelState.IsValid) return View("Edit", await Populate(input, cancellationToken));

        bool Check(IdentityResult result)
        {
            foreach (var error in result.Errors) ModelState.AddModelError(string.Empty, error.Description);
            return result.Succeeded;
        }
        if (id is null && !Check(await users.CreateAsync(user, input.Password!)))
            return View("Edit", await Populate(input, cancellationToken));
        if (id is not null && !string.IsNullOrEmpty(input.Password))
        {
            var token = await users.GeneratePasswordResetTokenAsync(user);
            if (!Check(await users.ResetPasswordAsync(user, token, input.Password)))
                return View("Edit", await Populate(input, cancellationToken));
        }
        if (input.FullAccess != wasAdmin && !Check(input.FullAccess
                ? await users.AddToRoleAsync(user, "Administrators")
                : await users.RemoveFromRoleAsync(user, "Administrators")))
            return View("Edit", await Populate(input, cancellationToken));
        var existing = (await users.GetClaimsAsync(user)).Where(claim => claim.Type == ProjectAccess.ClaimType).ToList();
        if (!Check(await users.RemoveClaimsAsync(user, existing))) return View("Edit", await Populate(input, cancellationToken));
        if (!input.FullAccess && !Check(await users.AddClaimsAsync(user, input.ProjectIds.Select(projectId => new Claim(ProjectAccess.ClaimType, projectId.ToString())))))
            return View("Edit", await Populate(input, cancellationToken));
        if (!Check(await users.SetLockoutEnabledAsync(user, true)) ||
            !Check(await users.SetLockoutEndDateAsync(user, input.Enabled ? null : DateTimeOffset.MaxValue)) ||
            !Check(await users.UpdateSecurityStampAsync(user)))
            return View("Edit", await Populate(input, cancellationToken));
        db.AuditLogs.Add(new AuditLog { ActorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            Action = id is null ? "UserCreated" : "UserAccessUpdated", EntityType = "User", EntityId = user.Id,
            SafeDetails = $"FullAccess={input.FullAccess}; Enabled={input.Enabled}; Projects={(input.FullAccess ? 0 : input.ProjectIds.Count)}" });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        TempData["Success"] = "User access saved. Share the login details securely. Existing sessions must sign in again.";
        return RedirectToAction(nameof(Index));
    }
}

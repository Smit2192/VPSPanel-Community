using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;

namespace VpsDeploymentPanel.Web.Services;

public sealed class ProjectAccess(ApplicationDbContext db)
{
    public const string ClaimType = "panel:project-access";

    public static Guid[] ParseProjectIds(IEnumerable<string?> values) => values
        .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
        .Where(id => id != Guid.Empty).Distinct().ToArray();

    public async Task<Guid[]> AllowedIds(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return [];
        var values = await db.UserClaims.AsNoTracking()
            .Where(claim => claim.UserId == userId && claim.ClaimType == ClaimType)
            .Select(claim => claim.ClaimValue).ToListAsync(cancellationToken);
        return ParseProjectIds(values);
    }
}

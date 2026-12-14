using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo agency's own role (roadmap 1.3R PR 3a, "How the demo keeps working"): "Reserve officer", a copy of Patrol officer
/// without <c>case.work</c> (a reserve officer writes their own reports, arrests and citations, at own scope as Patrol officer
/// does, and is assigned no cases), based on Officer, held by nobody, so the roles screens show a custom role. The nightly
/// reset empties the records database, so the seeder makes it again with a new key; nothing points at the old one, because
/// nobody is given it. Written to the role's row directly, as the demo's other role rows are, and audited all the same (its
/// <c>Role</c> <c>Created</c> row).
/// </summary>
internal static class DemoRoles
{
    /// <summary>The demo role's name.</summary>
    internal const string ReserveOfficerName = "Reserve officer";

    /// <summary>The demo role's description.</summary>
    internal const string ReserveOfficerDescription =
        "Volunteer officers who write their own reports, arrests and citations, and are assigned no cases.";

    /// <summary>Adds the role once; a start that cannot add it carries on without it.</summary>
    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            await EnsureReserveOfficerAsync(sp, db, jurisdictionId, agencyId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the reserve officer role.");
        }
    }

    /// <summary>
    /// Makes the reserve officer's role unless the agency already has a role of its own by that name, or another of its roles
    /// took the name (R4), which is left as it is.
    /// </summary>
    internal static async Task EnsureReserveOfficerAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        // Every row the agency had, deleted ones included, so the key is never one it used (R1).
        var rows = await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId && r.AgencyId == agencyId)
            .ToListAsync();
        if (AgencyRoleNames.NameRefusal(ReserveOfficerName, key: null, rows.Where(r => !r.IsDeleted)) is not null)
            return;

        var used = rows.Select(r => r.RoleName).ToHashSet(StringComparer.Ordinal);
        var key = AgencyRoleNames.NewCustomKey();
        while (used.Contains(key))
            key = AgencyRoleNames.NewCustomKey();

        var officer = RoleGrants.StoredDefaults(RoleNames.Officer).ToArray();
        var grants = officer.Where(g => AgencyRole.PermissionOf(g) != Permissions.CaseWork).ToArray();
        db.AgencyRoles.Add(AgencyRole.CreateCustom(jurisdictionId, agencyId, key, ReserveOfficerName, ReserveOfficerDescription,
            basedOn: RoleNames.Officer, grants, basedOnDefaults: officer, copiedFrom: RoleNames.Officer));
        await db.SaveChangesAsync();
        sp.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Drops the retired permissions (<see cref="Permissions.Retired"/>: <c>demo.test-data</c>, whose Test Data page classic A3
/// removed, #707) from every role an agency edited that still stores one, once (classic A3b, the owner's ruling of 13
/// December, about 15:34). Nobody holds a retired permission (<see cref="RoleGrants.Held"/> keeps agency permissions only), so
/// this changes no one's access: it clears a name from the stored lists, so a later change of the role does not record the
/// removal of a permission nobody holds, and an export does not carry it.
/// <para>
/// Which roles: an edited role (<see cref="AgencyRole.Permissions"/> not null), not deleted, of any agency, that stores a retired
/// permission at any scope. A role that follows its default, or is kept on its legacy basis, stores no list and holds no retired
/// permission (the legacy sets leave them out, <see cref="RolePermissions.Legacy"/>). Each role is changed as the Roles page
/// changes one (<see cref="AgencyRole.SetPermissions"/>): its other grants kept as stored, scopes included, and the application
/// writes its change row (removed <c>demo.test-data</c>, by the system, in the role's agency), which the row MAC interceptor
/// MACs; never a migration's SQL (the runbook's migration rule 7, the owner's ruling of 9 December, Source #620). A list that
/// then equals the default is stored as following it, as the Roles page stores one.
/// </para>
/// <para>
/// Once (<see cref="CompletedDataStep"/>), through <see cref="OneTimeDataStep"/>: best effort, a failure is logged and the next
/// start tries again. No schema change; the previous image runs on the result, since no request of it needs the permission.
/// </para>
/// </summary>
public static class RetiredPermissionCleanup
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "classic-a3b/retired-permissions";

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Dropping retired permissions from edited roles (classic A3b)",
            async (db, tenant, ct) =>
            {
                var changed = await DropAsync(db, tenant, logger, ct);
                foreach (var role in changed)
                    logger.LogWarning(
                        "Dropped the retired permissions from the edited {Role} role of agency {AgencyId} (classic A3b).",
                        role.RoleName, role.AgencyId);
                return changed.Select(r => r.AgencyId).Distinct().ToList();
            }, cancellationToken);

    /// <summary>
    /// Takes every retired permission off each edited role that stores one, saving each jurisdiction's roles under it so their
    /// change rows go to that jurisdiction. Returns the roles changed. The caller commits (<see cref="OneTimeDataStep"/>).
    /// </summary>
    internal static async Task<IReadOnlyList<AgencyRole>> DropAsync(
        AppDbContext db, ITenantProvider tenant, ILogger logger, CancellationToken cancellationToken)
    {
        // Past every filter: no user is signed in, and the step covers every jurisdiction.
        var edited = await db.AgencyRoles.IgnoreQueryFilters()
            .Where(r => !r.IsDeleted && r.Permissions != null)
            .ToListAsync(cancellationToken);

        var changed = new List<AgencyRole>();
        foreach (var jurisdiction in edited.GroupBy(r => r.JurisdictionId))
        {
            tenant.SetJurisdictionId(jurisdiction.Key);
            foreach (var role in jurisdiction)
            {
                var defaults = RoleGrants.StoredDefaults(role.RoleName).ToArray();
                var stored = role.EffectiveGrants(defaults);
                if (!stored.Any(g => Permissions.Retired.Contains(AgencyRole.PermissionOf(g))))
                    continue;
                try
                {
                    // The grants as stored, so a narrower scope, or a name this release does not know, stays as it was.
                    role.SetPermissions(stored.Where(g => !Permissions.Retired.Contains(AgencyRole.PermissionOf(g))).ToList(), defaults);
                    changed.Add(role);
                }
                catch (ArgumentException ex)
                {
                    // A list the Roles page could not have stored (edited by hand): left alone, for the runbook. Nobody holds
                    // the retired permission whatever it says.
                    logger.LogWarning(ex,
                        "Did not drop the retired permissions from the edited {Role} role {RoleId} of agency {AgencyId}: its stored list cannot be saved again.",
                        role.RoleName, role.Id, role.AgencyId);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        return changed;
    }
}

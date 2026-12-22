using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives the roles an agency edited the permissions later added to their defaults that nobody in such an agency could
/// otherwise give (roadmap 1.3 PR 6; the owner's rulings of 6 December 2026, 15:05 UTC): an edited role stores its whole
/// list and never picks up a permission added to its default, and nobody gives a role what they do not hold (D37).
/// <list type="bullet">
/// <item><c>restricted.internal</c> to an edited Command role (1.3 PR 4c gave it to the Command default; #509's data step
/// for edited roles);</item>
/// <item><c>record.restrict</c> to an edited Supervisor role (the same);</item>
/// <item><c>records.route</c> (D38) to an edited Supervisor, Admin and Records role that holds <c>records.write</c>, as their
/// defaults hold it (1.3 PR 5 third part made moving a record need it; until now those roles could not move records).</item>
/// </list>
/// Each at the scope the role's default holds it at now (unit for a Supervisor's, agency otherwise), which reaches as far as
/// agency until the agency sets <c>OrganizationScope</c> to <c>Units</c>. Officer and Investigator get nothing: routing is
/// supervisory (D38), and their defaults hold no <c>records.route</c>.
/// <para>
/// Only roles with a list of their own (<see cref="AgencyRole.Permissions"/> not null), not deleted; a role that follows its
/// default, or is kept on its legacy basis, holds these already. A role that holds a grant of the permission at any scope
/// keeps it as it is; one whose change rows name it among <c>Removed</c> (taken off on the Roles page, or by an imported
/// configuration) is left without it. Each role is changed as the Roles page changes one (<see cref="AgencyRole.SetPermissions"/>),
/// so the application writes its change row (<c>AgencyRolePermissionsChanged</c>, by the system, in the role's agency), which
/// the row MAC interceptor MACs (the runbook's migration rule 7). Once (<see cref="CompletedDataStep"/>), through
/// <see cref="OneTimeDataStep"/>.
/// </para>
/// </summary>
public static class EditedRoleDefaultsGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.3/edited-role-defaults";

    /// <summary>What each edited role gets, and the permission it must hold for it (null for none).</summary>
    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
    [
        (RoleNames.Command, Permissions.RestrictedInternal, null),
        (RoleNames.Supervisor, Permissions.RecordRestrict, null),
        (RoleNames.Supervisor, Permissions.RecordsRoute, Permissions.RecordsWrite),
        (RoleNames.Admin, Permissions.RecordsRoute, Permissions.RecordsWrite),
        (RoleNames.Records, Permissions.RecordsRoute, Permissions.RecordsWrite),
    ];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited roles the permissions their defaults gained (roadmap 1.3 PR 6)",
            async (db, tenant, ct) =>
            {
                var granted = await GrantAsync(db, tenant, logger, ct);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1.3 PR 6).",
                        string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);

    /// <summary>
    /// Gives each edited role what it lacks of <see cref="Grants"/>, saving each jurisdiction's under its tenant so their change
    /// rows go to it. Returns the roles changed with what each was given. The caller saves and commits the step's mark.
    /// </summary>
    internal static Task<IReadOnlyList<(AgencyRole Role, IReadOnlyList<string> Added)>> GrantAsync(
        AppDbContext db, ITenantProvider tenant, ILogger logger, CancellationToken cancellationToken)
        => GrantAsync(db, tenant, logger, Grants, cancellationToken);

    /// <summary>
    /// Gives each edited role what it lacks of <paramref name="grants"/> (a role, a permission, and a permission the role must
    /// hold for it), as described above, unless the agency took it off; shared with later steps of the same kind
    /// (<see cref="EditedRecordsRoleNibrsSubmitGrant"/>, <see cref="EditedRoleEvidenceGrant"/>, <see cref="EditedRoleFieldContactGrant"/>).
    /// </summary>
    /// <param name="onlyWithAgencyWide">
    /// The permission a role must hold counts only when held agency-wide: a role the agency narrowed to part of it is left
    /// out, with a warning (<see cref="EditedRecordsRoleNibrsSubmitGrant"/>: an agency-wide permission is not given to a role
    /// the agency limited).
    /// </param>
    /// <param name="notWith">
    /// The permissions kept apart from each permission given (a separation of duties): a role holding one of them is left
    /// without it, with a warning (<see cref="EditedRoleEvidenceGrant.KeptApart"/>).
    /// </param>
    /// <param name="withheldBecause">
    /// Why a permission is not given to a role, or null to give it: the role is left without it, with the reason in a warning
    /// (<see cref="EditedRoleInterfaceGrant"/>: restricted access in an agency that enforces the separation rule).
    /// </param>
    internal static async Task<IReadOnlyList<(AgencyRole Role, IReadOnlyList<string> Added)>> GrantAsync(
        AppDbContext db, ITenantProvider tenant, ILogger logger, IReadOnlyList<(string Role, string Permission, string? OnlyWith)> grants,
        CancellationToken cancellationToken, bool onlyWithAgencyWide = false, IReadOnlyDictionary<string, string[]>? notWith = null,
        Func<AgencyRole, string, string?>? withheldBecause = null)
    {
        var roleNames = grants.Select(g => g.Role).Distinct().ToList();
        // Past every filter: no user is signed in, and the step covers every jurisdiction.
        var edited = await db.AgencyRoles.IgnoreQueryFilters()
            .Where(r => roleNames.Contains(r.RoleName) && !r.IsDeleted && r.Permissions != null)
            .ToListAsync(cancellationToken);
        var removed = await OneTimeDataStep.RemovedFromRolesAsync(
            db, edited.Select(r => r.Id).ToList(), grants.Select(g => g.Permission).Distinct().ToList(), cancellationToken);

        var granted = new List<(AgencyRole, IReadOnlyList<string>)>();
        foreach (var jurisdiction in edited.GroupBy(r => r.JurisdictionId))
        {
            tenant.SetJurisdictionId(jurisdiction.Key);
            foreach (var role in jurisdiction)
            {
                var defaults = RoleGrants.StoredDefaults(role.RoleName).ToArray();
                var stored = role.EffectiveGrants(defaults);
                var held = stored.Select(AgencyRole.PermissionOf).ToHashSet(StringComparer.Ordinal);
                var add = new List<string>();
                foreach (var (_, permission, onlyWith) in grants.Where(g => g.Role == role.RoleName))
                {
                    if (held.Contains(permission) || (onlyWith is not null && !held.Contains(onlyWith)))
                        continue;
                    // A grant stored without a scope is agency-wide (PermissionScopes.Grant).
                    if (onlyWithAgencyWide && onlyWith is not null && !stored.Contains(onlyWith))
                    {
                        logger.LogWarning(
                            "Did not give {Permission} to the edited {Role} role of agency {AgencyId}: it holds {OnlyWith} only at a narrower scope.",
                            permission, role.RoleName, role.AgencyId, onlyWith);
                        continue;
                    }
                    if (removed.TryGetValue(role.Id, out var takenOff) && takenOff.Contains(permission))
                    {
                        logger.LogWarning(
                            "Did not give {Permission} to the edited {Role} role of agency {AgencyId}: the agency took it off.",
                            permission, role.RoleName, role.AgencyId);
                        continue;
                    }
                    if (notWith is not null && notWith.TryGetValue(permission, out var apart)
                        && apart.Where(held.Contains).ToList() is { Count: > 0 } conflicting)
                    {
                        logger.LogWarning(
                            "Did not give {Permission} to the edited {Role} role of agency {AgencyId}: it holds {Conflicting}, which are kept apart from it.",
                            permission, role.RoleName, role.AgencyId, string.Join(", ", conflicting));
                        continue;
                    }
                    if (withheldBecause?.Invoke(role, permission) is { } reason)
                    {
                        logger.LogWarning(
                            "Did not give {Permission} to the edited {Role} role of agency {AgencyId}: {Reason}.",
                            permission, role.RoleName, role.AgencyId, reason);
                        continue;
                    }
                    add.Add(PermissionScopes.Grant(permission, RolePermissions.ScopeFor(role.RoleName, permission)));
                }
                if (add.Count == 0)
                    continue;
                try
                {
                    // The grants as stored, so a narrower scope, or a name this release does not know, stays as it was.
                    role.SetPermissions([.. stored, .. add], defaults);
                    granted.Add((role, add));
                }
                catch (ArgumentException ex)
                {
                    // A list the Roles page could not have stored (edited by hand, or too long): left alone, for the runbook.
                    logger.LogWarning(ex,
                        "Did not give {Permissions} to the edited {Role} role of agency {AgencyId}: its stored list cannot take them.",
                        string.Join(", ", add), role.RoleName, role.AgencyId);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        return granted;
    }
}

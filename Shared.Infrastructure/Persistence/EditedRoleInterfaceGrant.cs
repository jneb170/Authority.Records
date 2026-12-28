using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives the roles an agency edited the interface engine's permissions (roadmap 1G.0 PR 1, D35; the specification's
/// "Permissions, visibility and audit": "An agency that edited its roles gets the new permissions the way
/// <c>GrantNewPermissionsToEditedRoles</c> did it") that nobody in such an agency could otherwise give them. An edited role
/// stores its whole list and never picks up a permission added to its default, nobody gives a role what they do not hold
/// (1.3, D37), and nobody accepts a pending default on their own role (1.3R, R9):
/// <list type="bullet">
/// <item>an edited Admin role gets what its default gained (<c>interface.read</c>, <c>.configure</c>, <c>.activate</c>,
/// <c>.keys</c>, <c>.review</c>, <c>.replay</c>, <c>.content</c>, <c>.audit</c> and <c>call.read</c>): without them the
/// agency administrator could neither set up a connection nor give the roles whose defaults gained them, as the 1.21 PR 4
/// migration found for <c>reports.run</c>;</item>
/// <item>an edited Records, Records supervisor, Supervisor or Investigator role gets <c>call.remarks</c>, as its default holds
/// it: restricted access (<see cref="RolePermissions.RestrictedAccess"/>), which no administrator holds by default, so nobody
/// could add it to the role (as the 1.15 step gave <c>nibrs.submit</c>); with <c>call.read</c>, which it requires (D35). A
/// role that also holds <c>admin.users</c> or <c>admin.roles</c> is left without it, with a warning (<see cref="KeptApart"/>):
/// restricted access is kept apart from managing users and roles ("User administration and restricted access", 1.3 PR 7c),
/// as <see cref="EditedRoleEvidenceGrant"/> keeps disposal approval, and the agency decides on its Roles page.</item>
/// </list>
/// <para>
/// Why it cannot add to a conflict an agency enforces, so it does not call
/// <c>ISeparationOfDuties.ThrowIfRoleChangesConflictAsync</c> (the roles-assignments review pack): no agency's own pair can
/// name these permissions, which are new in this release, before the step runs at start; of what it gives, only
/// <c>call.remarks</c> is on a side of the built-in rule (restricted access), and it is not given in an agency that enforces
/// that rule (<see cref="EnforcingAgenciesAsync"/>), where a holder's other roles could put it beside <c>admin.users</c>:
/// that agency gives it on its Roles page, which checks every holder. Elsewhere (Warn, the default, or Off) the rule refuses
/// nothing, and a role that itself manages users or roles is still left without it.
/// </para>
/// What the other roles' defaults gained is not restricted access, and the administrator, holding it after this step, accepts
/// it on the Roles page, where it shows as added to the default since (1.3R, R9).
/// <para>
/// Each at agency scope, as every default holds these. Only roles with a list of their own, not deleted; a role that holds a
/// grant of the permission keeps it as it is, and one whose change rows name it among <c>Removed</c> is left without it. Each
/// role is changed as the Roles page changes one, so the application writes its change row (<c>AgencyRolePermissionsChanged</c>,
/// by the system, in the role's agency), which the row MAC interceptor MACs. Once (<see cref="CompletedDataStep"/>), through
/// <see cref="OneTimeDataStep"/>: a role an agency strips of one of them afterwards keeps it off. A fresh database (no roles)
/// only marks the step done.
/// </para>
/// </summary>
public static class EditedRoleInterfaceGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1G.0/edited-role-interfaces";

    /// <summary>The roles that get a call's remarks, as their defaults hold it.</summary>
    private static readonly string[] RemarksRoles = [RoleNames.Records, RoleNames.RecordsSupervisor, RoleNames.Supervisor, RoleNames.Investigator];

    /// <summary>What each edited role gets (none needs another permission for it).</summary>
    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
    [
        (RoleNames.Admin, Permissions.InterfaceRead, null),
        (RoleNames.Admin, Permissions.InterfaceConfigure, null),
        (RoleNames.Admin, Permissions.InterfaceActivate, null),
        (RoleNames.Admin, Permissions.InterfaceKeys, null),
        (RoleNames.Admin, Permissions.InterfaceReview, null),
        (RoleNames.Admin, Permissions.InterfaceReplay, null),
        (RoleNames.Admin, Permissions.InterfaceContent, null),
        (RoleNames.Admin, Permissions.InterfaceAudit, null),
        (RoleNames.Admin, Permissions.CallRead, null),
        .. RemarksRoles.SelectMany(role => new (string, string, string?)[] { (role, Permissions.CallRead, null), (role, Permissions.CallRemarks, null) }),
    ];

    /// <summary>The permissions kept apart from each given: restricted access from managing users and roles.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> KeptApart = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Permissions.CallRemarks] = [Permissions.AdminUsers, Permissions.AdminRoles],
    };

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited roles the interface engine's permissions (roadmap 1G.0 PR 1)",
            async (db, tenant, ct) =>
            {
                var enforcing = await EnforcingAgenciesAsync(db, ct);
                var granted = await EditedRoleDefaultsGrant.GrantAsync(db, tenant, logger, Grants, ct, notWith: KeptApart,
                    withheldBecause: (role, permission) => RolePermissions.RestrictedAccess.Contains(permission) && enforcing.Contains(role.AgencyId)
                        ? "the agency enforces \"User administration and restricted access\", so it is given on the Roles page, which checks each holder's other roles"
                        : null);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1G.0 PR 1).",
                        string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);

    /// <summary>The agencies, in every jurisdiction, whose "User administration and restricted access" rule is Enforce.</summary>
    internal static async Task<IReadOnlySet<Guid>> EnforcingAgenciesAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        // Past every filter: no user is signed in, and the step covers every jurisdiction. A reset setting is soft deleted.
        var rows = await db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.Key == ConfigurationKeys.UserAdminRestrictedMode && !c.IsDeleted)
            .Select(c => new { c.AgencyId, c.Value })
            .ToListAsync(cancellationToken);
        return rows.Where(r => SeparationModes.FromConfigValue(r.Value) == SeparationModes.Enforce).Select(r => r.AgencyId).ToHashSet();
    }
}

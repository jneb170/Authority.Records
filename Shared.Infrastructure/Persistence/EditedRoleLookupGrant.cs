using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives the roles an agency edited the permissions of state and national lookups as their defaults hold them (roadmap 1G.1 PR 18a, D6). An edited role stores its whole
/// list and never picks up a permission added to its default. All but <c>lookup.configure</c> are restricted access, which no administrator holds by default and nobody gives a
/// role without holding it (1.3, D37), so without this step nobody in such an agency could ever run a lookup or name an operator.
/// </summary>
/// <remarks>
/// <para>
/// None of the restricted ones goes to a role that also holds <c>admin.users</c> or <c>admin.roles</c> (<see cref="KeptApart"/>, with a warning), nor to any role of an agency that
/// enforces "User administration and restricted access" (<see cref="EditedRoleInterfaceGrant.EnforcingAgenciesAsync"/>), where a holder's other roles could put it beside
/// <c>admin.users</c>: that agency gives it on its Roles page, which checks every holder. It therefore adds to no conflict an agency enforces and does not call
/// <c>ISeparationOfDuties.ThrowIfRoleChangesConflictAsync</c>: no agency's own pair can name permissions that are new in this release, and the built-in rule refuses nothing
/// elsewhere, as <see cref="EditedRoleInterfaceGrant"/> explains.
/// </para>
/// <para>
/// Holding <c>lookup.run</c> lets nobody ask by itself: the person also needs an operator record, which a role with <c>lookup.operators</c> makes (D7), and the agency a live
/// connection to its state's switch. Once (<see cref="CompletedDataStep"/>), as the other steps: a role an agency strips of one of them afterwards keeps it off.
/// </para>
/// </remarks>
public static class EditedRoleLookupGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1G.1/edited-role-lookups";

    private static readonly string[] Of =
    [
        Permissions.LookupRun, Permissions.LookupHistory, Permissions.LookupFile, Permissions.LookupAnswers, Permissions.LookupDisseminate, Permissions.LookupAudit,
        Permissions.LookupOperators, Permissions.LookupConfigure,
    ];

    /// <summary>What each edited role gets: what its default holds of them.</summary>
    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
        RoleNames.Agency.SelectMany(role => Of.Where(RolePermissions.For(role).Contains).Select(permission => (role, permission, (string?)null))).ToList();

    /// <summary>The permissions kept apart from each given: restricted access from managing users and roles.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> KeptApart = Of.Where(RolePermissions.RestrictedAccess.Contains)
        .ToDictionary(p => p, _ => new[] { Permissions.AdminUsers, Permissions.AdminRoles }, StringComparer.Ordinal);

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited roles the permissions of state and national lookups (roadmap 1G.1 PR 18a)",
            async (db, tenant, ct) =>
            {
                var enforcing = await EditedRoleInterfaceGrant.EnforcingAgenciesAsync(db, ct);
                var granted = await EditedRoleDefaultsGrant.GrantAsync(db, tenant, logger, Grants, ct, notWith: KeptApart,
                    withheldBecause: (role, permission) => RolePermissions.RestrictedAccess.Contains(permission) && enforcing.Contains(role.AgencyId)
                        ? "the agency enforces \"User administration and restricted access\", so it is given on the Roles page, which checks each holder's other roles"
                        : null);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1G.1 PR 18a).", string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);
}

using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives the roles an agency edited the field contact permissions their defaults gained (roadmap 1.17 PR 2, D16 and A13; the
/// owner's answer of 7 December 2026 to the specification's open question 11: yes, as the defaults hold them). An edited role
/// stores its whole list and never picks up a permission added to its default, and nobody gives a role what they do not hold
/// (1.3, D37), so without this step no officer of such an agency could record a contact, and an administrator whose own role is
/// edited could not give it to them.
/// <para>
/// Unlike <see cref="EditedRoleEvidenceGrant"/> and <see cref="EditedRoleInterfaceGrant"/>, which give an edited role only what
/// its agency could not add by itself, every role whose default gained one is given it, as the owner answered. None of these
/// is restricted access (<see cref="RolePermissions.RestrictedAccess"/>) and no separation of duties names one, so none is
/// kept apart from what a role holds.
/// </para>
/// <para>
/// Each at the scope the role's default holds it at (agency for all of these). Only roles with a list of their own, not
/// deleted; a role that holds a grant of the permission keeps it as it is, and one whose change rows name it among
/// <c>Removed</c> is left without it. Each role is changed as the Roles page changes one, so the application writes its change
/// row (<c>AgencyRolePermissionsChanged</c>, by the system, in the role's agency), which the row MAC interceptor MACs. Once
/// (<see cref="CompletedDataStep"/>), through <see cref="OneTimeDataStep"/>: a role an agency strips of one of them afterwards
/// keeps it off. A fresh database (no roles) only marks the step done.
/// </para>
/// </summary>
public static class EditedRoleFieldContactGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.17/edited-role-field-contacts";

    private static readonly string[] Read = [Permissions.FieldContactRead];
    private static readonly string[] Work = [.. Read, Permissions.FieldContactWrite];
    private static readonly string[] Oversight = [.. Work, Permissions.FieldContactReview, Permissions.FieldContactDelete];

    /// <summary>
    /// What each edited role gets: written out, not read from <see cref="RolePermissions"/>, so that a later change of a
    /// default does not change what this step gives a database it has yet to run on.
    /// </summary>
    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
    [
        .. For(RoleNames.Admin, [.. Oversight, Permissions.FieldContactManage]),
        .. For(RoleNames.Command, Read),
        .. For(RoleNames.Supervisor, Oversight),
        .. For(RoleNames.Officer, Work),
        .. For(RoleNames.Investigator, Work),
        .. For(RoleNames.InvestigationsSupervisor, Work),
        .. For(RoleNames.Records, [.. Work, Permissions.FieldContactManage]),
        .. For(RoleNames.RecordsSupervisor, [.. Work, Permissions.FieldContactManage]),
        .. For(RoleNames.Analyst, Read),
    ];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited roles the field contact permissions (roadmap 1.17 PR 2)",
            async (db, tenant, ct) =>
            {
                var granted = await EditedRoleDefaultsGrant.GrantAsync(db, tenant, logger, Grants, ct);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1.17 PR 2).",
                        string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);

    private static IEnumerable<(string Role, string Permission, string? OnlyWith)> For(string role, IEnumerable<string> permissions)
        => permissions.Select(p => (role, p, (string?)null));
}

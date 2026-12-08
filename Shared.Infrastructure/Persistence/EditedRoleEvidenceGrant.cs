using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives the roles an agency edited the evidence permissions (roadmap 1.11 PR 2, D23) that nobody in such an agency could
/// otherwise give them. An edited role stores its whole list and never picks up a permission added to its default, and nobody
/// gives a role, or adds to one, what they do not hold (1.3, D37):
/// <list type="bullet">
/// <item>an edited Admin role gets <c>evidence.read</c>, <c>evidence.intake</c>, <c>evidence.audit</c> and
/// <c>evidence.manage</c>, which its default gained: without them the agency administrator could no longer give the Officer,
/// Investigator, Records or other roles whose defaults gained them, nor reset the sign-in of their users (as the 1.21 PR 4
/// step found for <c>reports.run</c>);</item>
/// <item>an edited Evidence technician role gets <c>evidence.custody</c>, and an edited Supervisor, Command or Records
/// supervisor role <c>evidence.hold</c> and <c>evidence.approve-disposition</c>, as their defaults hold them: restricted access
/// (<see cref="RolePermissions.RestrictedAccess"/>), which no administrator holds by default, so nobody could add them to the
/// role (as the 1.3 PR 6 step gave <c>record.restrict</c> and <c>restricted.internal</c>); each with <c>evidence.read</c>,
/// which every evidence act requires (D34).</item>
/// </list>
/// Officer, Investigator, Investigations supervisor, Records and Auditor get nothing: what their defaults gained is not
/// restricted access, so the agency administrator can add it on the Roles page. A role is never given one half of a duty the
/// spec keeps apart (D15, D23) while it holds the other (<see cref="KeptApart"/>): no approval of a disposition to a role that
/// holds custody, <c>admin.users</c> or <c>admin.roles</c>, and no custody to a role that holds approval. Such a role is left
/// without it and the log names it; the agency decides on its Roles page.
/// <para>
/// Each at the scope the role's default holds it at (agency for all of these). Only roles with a list of their own
/// (<see cref="AgencyRole.Permissions"/> not null), not deleted; a role that follows its default, or is kept on its legacy
/// basis, holds these already. A role that holds a grant of the permission keeps it as it is, and one whose change rows name
/// it among <c>Removed</c> is left without it. Each role is changed as the Roles page changes one, so the application writes
/// its change row (<c>AgencyRolePermissionsChanged</c>, by the system, in the role's agency), which the row MAC interceptor
/// MACs (the runbook's migration rule 7). Once (<see cref="CompletedDataStep"/>), through <see cref="OneTimeDataStep"/>: a role
/// an agency strips of one of them afterwards keeps it off. A fresh database (no roles) only marks the step done.
/// </para>
/// </summary>
public static class EditedRoleEvidenceGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.11/edited-role-evidence";

    /// <summary>What each edited role gets (none needs another permission for it).</summary>
    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
    [
        (RoleNames.Admin, Permissions.EvidenceRead, null),
        (RoleNames.Admin, Permissions.EvidenceIntake, null),
        (RoleNames.Admin, Permissions.EvidenceAudit, null),
        (RoleNames.Admin, Permissions.EvidenceManage, null),
        (RoleNames.EvidenceTechnician, Permissions.EvidenceRead, null),
        (RoleNames.EvidenceTechnician, Permissions.EvidenceCustody, null),
        (RoleNames.Supervisor, Permissions.EvidenceRead, null),
        (RoleNames.Supervisor, Permissions.EvidenceHold, null),
        (RoleNames.Supervisor, Permissions.EvidenceApproveDisposition, null),
        (RoleNames.Command, Permissions.EvidenceRead, null),
        (RoleNames.Command, Permissions.EvidenceHold, null),
        (RoleNames.Command, Permissions.EvidenceApproveDisposition, null),
        (RoleNames.RecordsSupervisor, Permissions.EvidenceRead, null),
        (RoleNames.RecordsSupervisor, Permissions.EvidenceHold, null),
        (RoleNames.RecordsSupervisor, Permissions.EvidenceApproveDisposition, null),
    ];

    /// <summary>
    /// The pairs D23 keeps apart (1.3 PR 7 lists them as permission conflicts): a role holding any permission on the right is
    /// not given the one on the left.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> KeptApart = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Permissions.EvidenceApproveDisposition] = [Permissions.EvidenceCustody, Permissions.AdminUsers, Permissions.AdminRoles],
        [Permissions.EvidenceCustody] = [Permissions.EvidenceApproveDisposition],
    };

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited roles the evidence permissions (roadmap 1.11 PR 2)",
            async (db, tenant, ct) =>
            {
                var granted = await EditedRoleDefaultsGrant.GrantAsync(db, tenant, logger, Grants, ct, notWith: KeptApart);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1.11 PR 2).",
                        string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);
}

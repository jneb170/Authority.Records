using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives <c>nibrs.submit</c> (roadmap 1.15, D23) to each Records and records supervisor role an agency edited that holds
/// <c>nibrs.report</c>, once. An edited role stores its whole list and never picks up a permission later added to its
/// default, and nobody gives a role what they do not hold (1.3, D37); <c>nibrs.submit</c> is restricted access, which the
/// agency administrator does not hold. So in an agency whose records roles were edited before 1.15, nobody would hold the
/// monthly NIBRS submission and nobody could give it, as with <c>reports.public</c> and <c>audit.manage</c> before
/// (<see cref="EditedRoleGrant"/>, <see cref="EditedAdminAuditManageGrant"/>).
/// <para>
/// A role that does not hold <c>nibrs.report</c> gets nothing: the agency took NIBRS reporting off it; nor does one that holds
/// it only at a scope narrower than agency, since <c>nibrs.submit</c> is agency-wide and its file holds every record of the
/// month (a warning names each such role, for the agency to decide on its Roles page). A role whose change
/// rows name <c>nibrs.submit</c> among <c>Removed</c> is left without it. A role that follows its default, or is kept on its
/// legacy basis, holds it already through the default. Each role is changed as the Roles page changes one, so its change row
/// is written and MAC'd by the application (the runbook's migration rule 7), through <see cref="EditedRoleDefaultsGrant"/>'s
/// shared step. Once (<see cref="CompletedDataStep"/>), through <see cref="OneTimeDataStep"/>.
/// No schema change, so the previous image runs on the result.
/// </para>
/// </summary>
public static class EditedRecordsRoleNibrsSubmitGrant
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.15/edited-records-nibrs-submit";

    /// <summary>What each edited role gets, and the permission it must hold for it.</summary>
    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
    [
        (RoleNames.Records, Permissions.NibrsSubmit, Permissions.NibrsReport),
        (RoleNames.RecordsSupervisor, Permissions.NibrsSubmit, Permissions.NibrsReport),
    ];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited records roles the NIBRS submission (roadmap 1.15)",
            async (db, tenant, ct) =>
            {
                var granted = await EditedRoleDefaultsGrant.GrantAsync(db, tenant, logger, Grants, ct, onlyWithAgencyWide: true);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1.15).",
                        string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);
}

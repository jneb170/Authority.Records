using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives each Admin role an agency edited <c>admin.geofile</c>, which its default gained (roadmap 1.12 PR 5a, D27). An edited role stores its
/// whole list and never picks up a permission added to its default, nobody gives a role what they do not hold (1.3, D37), and nobody
/// accepts a pending default on their own role (1.3R, R9): without this, no one in such an agency could load its beats or let anyone
/// else.
/// <para>
/// At agency scope, as the default holds it, and only to a role that holds <c>location.read</c>, which it requires. Not restricted access,
/// and on no side of a separation rule, so nothing an agency enforces stands against it. Only roles with a list of their own, not deleted;
/// one whose change rows name it among <c>Removed</c> is left without it. The application writes each role's change row, which the row MAC
/// interceptor MACs. Once (<see cref="Modules.Records.Domain.Entities.CompletedDataStep"/>), through <see cref="OneTimeDataStep"/>: a role an
/// agency strips of it afterwards keeps it off. A fresh database (no roles) only marks the step done.
/// </para>
/// </summary>
public static class EditedAdminGeofileGrant
{
    /// <summary>The key of the one-time step in <see cref="Modules.Records.Domain.Entities.CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.12/edited-admin-geofile";

    internal static readonly IReadOnlyList<(string Role, string Permission, string? OnlyWith)> Grants =
        [(RoleNames.Admin, Permissions.AdminGeofile, Permissions.LocationRead)];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Giving edited Admin roles the geofile permission (roadmap 1.12 PR 5a)",
            async (db, tenant, ct) =>
            {
                var granted = await EditedRoleDefaultsGrant.GrantAsync(db, tenant, logger, Grants, ct);
                foreach (var (role, added) in granted)
                    logger.LogWarning(
                        "Gave {Permissions} to the edited {Role} role of agency {AgencyId} (roadmap 1.12 PR 5a).",
                        string.Join(", ", added), role.RoleName, role.AgencyId);
                return granted.Select(g => g.Role.AgencyId).Distinct().ToList();
            }, cancellationToken);
}

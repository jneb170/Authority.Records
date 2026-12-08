using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Keeps each existing agency's roles on the access they had (roadmap 1.3 PR 6, D26), once. The default role set narrows
/// some defaults (an officer edits the reports they wrote, a dispatcher reads no reports, cases are the investigations
/// supervisor's to screen), and a role an agency never changed follows its default; so without this step an agency that was
/// already working would lose access overnight. Every agency with data in the records database (any incident, arrest,
/// citation, setting, role, module, picklist item or audit row) has each of the eight roles that existed before the default
/// role set (<see cref="RoleNames.BeforeDefaultRoleSet"/>) that it has not changed kept on its legacy basis: the role holds
/// what it held by default then (<see cref="RolePermissions.Legacy"/>) together with its current default, now and as later
/// releases add to it. A role the agency changed keeps its own list; one it never changed gets a row.
/// <para>
/// Each role kept writes its change row (<c>AgencyRoleKeptOnLegacyBasis</c>, by the system, in the role's agency, naming
/// what it keeps beyond the new default), through the application's context, which MACs it (the runbook's migration rule
/// 7). A records database empty at this start (a new install, the demo after its nightly reset) has no agency, so it only
/// marks the step done and every agency it later gets follows the new defaults. Runs before the demo seeder, which would
/// otherwise make the reset demo agency look like one with data. The Roles page shows a legacy role as changed, and its
/// reset puts it on the new default.
/// </para>
/// </summary>
public static class LegacyRoleBasis
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.3/legacy-role-basis";

    /// <param name="recordsDatabaseEmpty">True when the records database held nothing at this start: nothing to keep.</param>
    public static Task RunAsync(IServiceProvider services, ILogger logger, bool recordsDatabaseEmpty, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Keeping existing agencies' roles on their legacy basis (roadmap 1.3 PR 6)",
            async (db, tenant, ct) =>
            {
                if (recordsDatabaseEmpty)
                    return [];
                var kept = await KeepAsync(db, tenant, logger, ct);
                if (kept.Count > 0)
                    logger.LogWarning(
                        "Kept {Count} roles of {Agencies} existing agencies on their legacy basis (roadmap 1.3 PR 6, D26): they hold what they held before the default role set, with the new defaults.",
                        kept.Count, kept.Select(r => r.AgencyId).Distinct().Count());
                return kept.Select(r => r.AgencyId).Distinct().ToList();
            }, cancellationToken);

    /// <summary>
    /// Keeps the unchanged roles of every agency with data on their legacy basis, saving each jurisdiction's under its tenant so
    /// their change rows go to it. Returns the roles kept. The caller saves and commits the step's mark.
    /// </summary>
    internal static async Task<IReadOnlyList<AgencyRole>> KeepAsync(
        AppDbContext db, ITenantProvider tenant, ILogger logger, CancellationToken cancellationToken)
    {
        var agencies = await AgenciesWithDataAsync(db, cancellationToken);
        if (agencies.Count == 0)
            return [];

        var agencyIds = agencies.Select(a => a.AgencyId).ToList();
        // Past every filter: no user is signed in, and the step covers every jurisdiction. Deleted rows too, which hold the
        // unique index's place.
        var rows = await db.AgencyRoles.IgnoreQueryFilters()
            .Where(r => agencyIds.Contains(r.AgencyId))
            .ToListAsync(cancellationToken);

        var kept = new List<AgencyRole>();
        foreach (var jurisdiction in agencies.GroupBy(a => a.JurisdictionId))
        {
            tenant.SetJurisdictionId(jurisdiction.Key);
            foreach (var (jurisdictionId, agencyId) in jurisdiction)
            {
                foreach (var roleName in RoleNames.BeforeDefaultRoleSet)
                {
                    var row = rows.FirstOrDefault(r => r.AgencyId == agencyId && r.RoleName == roleName);
                    if (row is { IsDeleted: true })
                    {
                        logger.LogWarning(
                            "Did not keep the {Role} role of agency {AgencyId} on its legacy basis: its row is deleted, so it follows the new default.",
                            roleName, agencyId);
                        continue;
                    }
                    if (row is { IsCustomized: true })
                        continue; // The agency's own list, which no default changes.
                    if (row is null)
                    {
                        row = AgencyRole.Create(jurisdictionId, agencyId, roleName);
                        db.AgencyRoles.Add(row);
                    }
                    if (row.KeepOnLegacyBasis(RoleGrants.KeptByLegacyBasis(roleName)))
                        kept.Add(row);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        return kept;
    }

    /// <summary>
    /// Every agency with data in the records database, with its jurisdiction: an incident, arrest, citation, setting, role,
    /// module, picklist item or audit row of its own (D26). Deleted rows count; they are data the agency had.
    /// </summary>
    internal static async Task<IReadOnlyList<(Guid JurisdictionId, Guid AgencyId)>> AgenciesWithDataAsync(
        AppDbContext db, CancellationToken cancellationToken)
    {
        var found = new HashSet<(Guid, Guid)>();
        void Add<T>(IEnumerable<T> rows, Func<T, (Guid JurisdictionId, Guid AgencyId)> pair)
        {
            foreach (var (jurisdictionId, agencyId) in rows.Select(pair))
                if (jurisdictionId != Guid.Empty && agencyId != Guid.Empty)
                    found.Add((jurisdictionId, agencyId));
        }

        Add(await db.Incidents.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.Arrests.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.Citations.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.AgencyConfigurations.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.AgencyRoles.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.AgencyModules.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.PicklistItems.IgnoreQueryFilters().Select(r => new { r.JurisdictionId, r.AgencyId }).Distinct().ToListAsync(cancellationToken),
            r => (r.JurisdictionId, r.AgencyId));
        Add(await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.JurisdictionId != null && a.AgencyId != null)
                .Select(a => new { a.JurisdictionId, a.AgencyId })
                .Distinct()
                .ToListAsync(cancellationToken),
            a => (a.JurisdictionId!.Value, a.AgencyId!.Value));

        return found.OrderBy(a => a.Item1).ThenBy(a => a.Item2).ToList();
    }
}

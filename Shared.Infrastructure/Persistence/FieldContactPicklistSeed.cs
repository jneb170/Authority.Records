using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives each existing agency the three field contact picklists (roadmap 1.17 PR 2, Settings): why a contact was made, what a
/// person was to it and what officers did. A new agency gets them with its other lists (<c>AgencyDefaults</c>); an existing
/// one would otherwise have none until someone who may seed a list first opened it.
/// <para>
/// An existing agency is one that holds an item of any picklist, as every agency in use does. It is given the whole of each
/// list it holds no item of, one switched off or removed counting as held, so a list the agency has shaped is never added to.
/// Each item is added as the Picklists page adds one, so the application writes its change row (by the system, in the item's
/// agency and jurisdiction), which the row MAC interceptor MACs: not SQL in a migration (the runbook's migration rules 2 and 7).
/// </para>
/// <para>
/// Once (<see cref="CompletedDataStep"/>, through <see cref="OneTimeDataStep"/>). A fresh database (no agency) only marks the
/// step done; the demo seeder's agency then gets the lists with its others. Best effort: a failure is logged, startup
/// continues, nothing of the step is kept, and the next start tries again. No schema change, so the previous image runs on
/// the result; it does not list the types it does not know.
/// </para>
/// </summary>
public static class FieldContactPicklistSeed
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.17/field-contact-picklists";

    internal static readonly IReadOnlyList<string> Picklists =
        [PicklistTypes.FieldContactReason, PicklistTypes.FieldContactPersonRole, PicklistTypes.FieldContactAction];

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Adding the field contact picklists to existing agencies (roadmap 1.17 PR 2)",
            async (db, tenant, ct) =>
            {
                var added = await AddAsync(db, tenant, ct);
                foreach (var agency in added.GroupBy(i => i.AgencyId))
                    logger.LogWarning(
                        "Added the field contact picklists {Lists} to agency {AgencyId} (roadmap 1.17 PR 2).",
                        string.Join(", ", agency.Select(i => i.PicklistType).Distinct()), agency.Key);
                // No role changed, so no agency's cached roles are dropped.
                return [];
            }, cancellationToken);

    /// <summary>
    /// Adds each list to each existing agency that holds none of it, and returns the items added. Each jurisdiction's items
    /// are saved under it through <paramref name="tenant"/> (the context's tenant provider), so their change rows go to that
    /// jurisdiction. The caller holds the transaction.
    /// </summary>
    internal static async Task<IReadOnlyList<PicklistItem>> AddAsync(AppDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        // Past every filter: no user is signed in, and the step covers every jurisdiction and agency.
        var lists = await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
            .Select(i => new { i.JurisdictionId, i.AgencyId, i.PicklistType })
            .Distinct()
            .ToListAsync(cancellationToken);

        var added = new List<PicklistItem>();
        foreach (var jurisdiction in lists.GroupBy(l => l.JurisdictionId).OrderBy(g => g.Key))
        {
            var inJurisdiction = new List<PicklistItem>();
            foreach (var agency in jurisdiction.GroupBy(l => l.AgencyId).OrderBy(g => g.Key))
            {
                var held = agency.Select(l => l.PicklistType).ToHashSet(StringComparer.Ordinal);
                foreach (var type in Picklists.Where(t => !held.Contains(t)))
                    inJurisdiction.AddRange(PicklistDefaults.For(type).Select((item, order) => new PicklistItem(
                        jurisdiction.Key, agency.Key, type, item.Value, item.Label, order, isSystemDefault: true)));
            }

            if (inJurisdiction.Count == 0)
                continue;
            tenant.SetJurisdictionId(jurisdiction.Key);
            db.PicklistItems.AddRange(inJurisdiction);
            await db.SaveChangesAsync(cancellationToken);
            added.AddRange(inJurisdiction);
        }

        return added;
    }
}

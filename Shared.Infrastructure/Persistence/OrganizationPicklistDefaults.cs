using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives each existing agency the picklist defaults roadmap 1.13 PR 3a adds (D22, A1): the <c>LegalName</c> and
/// <c>TradeName</c> alias types (D6), the <c>Premises</c> address type (D7) and the four organization identifier types (D8).
/// An agency's picklists are seeded only for a list it holds no item of (<c>AgencyDefaults</c>, or the first listing of the
/// list), and a premises row or an organization's tax number needs an item, so without this step the features would be
/// missing in every existing agency until an administrator found "Add the defaults".
/// <para>
/// For each agency holding items of a list, each of the new defaults it does not hold is added by value (in any letter case,
/// an item switched off or removed counting as held, so an agency's own item and one it switched off stay as they are), after
/// its other items, as a system default. An agency holding no item of the list is left out: it gets the whole list, these
/// included, when the list is first seeded. Each item is added as the Picklists page adds one, so the application writes its
/// change row (by the system, in the item's agency and jurisdiction), which the row MAC interceptor MACs: not SQL in a
/// migration (the runbook's migration rule 7, the owner's answer on #620).
/// </para>
/// <para>
/// Once (<see cref="CompletedDataStep"/>, through <see cref="OneTimeDataStep"/>), so a default an agency later switches off is
/// never given back. A fresh database (no agency) only marks the step done; the demo seeder's agency then gets the defaults
/// when its lists are seeded. Best effort: a failure is logged, startup continues, nothing of the step is kept, and the next
/// start tries again; meanwhile only the new features are missing in those agencies. No schema change, so the previous image
/// runs on the result and shows the added items as any agency item.
/// </para>
/// </summary>
public static class OrganizationPicklistDefaults
{
    /// <summary>The key of the one-time step in <see cref="CompletedDataStep"/>.</summary>
    internal const string StepKey = "1.13/organization-picklist-defaults";

    /// <summary>The defaults the step adds, by list: the ones PR 3a added to <see cref="PicklistDefaults"/>.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Added = new Dictionary<string, IReadOnlyList<string>>
    {
        [PicklistTypes.AliasType] = [AliasTypes.LegalName, AliasTypes.TradeName],
        [PicklistTypes.NameAddressType] = [NameAddressTypes.Premises],
        [PicklistTypes.NameIdentifierType] = OrganizationIdentifierTypes.All,
    };

    public static Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
        => OneTimeDataStep.RunAsync(services, logger, StepKey, "Adding the organization picklist defaults to existing agencies (roadmap 1.13)",
            async (db, tenant, ct) =>
            {
                var added = await AddAsync(db, tenant, ct);
                foreach (var agency in added.GroupBy(i => i.AgencyId))
                    logger.LogWarning(
                        "Added the organization picklist defaults {Items} to agency {AgencyId} (roadmap 1.13).",
                        string.Join(", ", agency.Select(i => $"{i.PicklistType}: {i.Value}")), agency.Key);
                // No role changed, so no agency's cached roles are dropped.
                return [];
            }, cancellationToken);

    /// <summary>
    /// Adds each missing new default to each agency holding items of its list, and returns the items added. Each
    /// jurisdiction's items are saved under it through <paramref name="tenant"/> (the context's tenant provider), so their
    /// change rows go to that jurisdiction. The caller holds the transaction.
    /// </summary>
    internal static async Task<IReadOnlyList<PicklistItem>> AddAsync(AppDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        var types = Added.Keys.ToList();
        // Past every filter: no user is signed in, the step covers every jurisdiction and agency, and an item removed still
        // holds its value in the list's unique index.
        var held = await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
            .Where(i => types.Contains(i.PicklistType))
            .Select(i => new { i.JurisdictionId, i.AgencyId, i.PicklistType, i.Value, i.SortOrder })
            .ToListAsync(cancellationToken);

        var labels = types.ToDictionary(t => t, t => PicklistDefaults.For(t).ToDictionary(d => d.Value, d => d.Label, StringComparer.Ordinal));
        var added = new List<PicklistItem>();
        foreach (var jurisdiction in held.GroupBy(i => i.JurisdictionId).OrderBy(g => g.Key))
        {
            var inJurisdiction = new List<PicklistItem>();
            foreach (var list in jurisdiction.GroupBy(i => (i.AgencyId, i.PicklistType)).OrderBy(g => g.Key.AgencyId).ThenBy(g => g.Key.PicklistType))
            {
                var values = list.Select(i => i.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sortOrder = list.Max(i => i.SortOrder) + 1;
                foreach (var value in Added[list.Key.PicklistType].Where(v => !values.Contains(v)))
                    inJurisdiction.Add(new PicklistItem(jurisdiction.Key, list.Key.AgencyId, list.Key.PicklistType, value,
                        labels[list.Key.PicklistType][value], sortOrder++, isSystemDefault: true));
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

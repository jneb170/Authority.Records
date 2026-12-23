using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Region;

/// <summary>
/// The region's published picklists as the rest of the application asks for them (roadmap 3.11, D31): which lists may be
/// published, whether a lock stops an agency's change, and what a new agency's list starts from. Everything else reads the
/// agency's own <see cref="PicklistItem"/> rows.
/// </summary>
internal static class RegionPicklists
{
    /// <summary>The <see cref="DomainException.Code"/> of a change to a list the region has locked.</summary>
    public const string LockedCode = "picklist.region-locked";

    /// <summary>The lists a region may publish: every one that is not an official code table, whose codes are not a region's to choose.</summary>
    public static IReadOnlyList<string> Publishable { get; } = [.. PicklistTypes.All.Where(t => !OfficialPicklists.Contains(t))];

    /// <summary>The region's list of the type, one it withdrew as null. For reading: nothing of it is tracked.</summary>
    public static Task<JurisdictionPicklist?> FindAsync(
        IApplicationDbContext db, Guid jurisdictionId, string picklistType, CancellationToken cancellationToken) =>
        db.JurisdictionPicklists.AsNoTracking().Include(l => l.Items)
            .FirstOrDefaultAsync(l => l.JurisdictionId == jurisdictionId && l.PicklistType == picklistType, cancellationToken);

    /// <summary>The types the signed-in user's region has locked: the jurisdiction filter stays on.</summary>
    public static async Task<IReadOnlySet<string>> LockedTypesAsync(IApplicationDbContext db, CancellationToken cancellationToken) =>
        (await db.JurisdictionPicklists.AsNoTracking()
            .Where(l => l.Locked)
            .Select(l => l.PicklistType)
            .ToListAsync(cancellationToken))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Refuses an agency's change to the items of a list its region has locked. The list's "a value is required" flag is the
    /// agency's own rule about its records, not part of the list, so it is not asked for that.
    /// </summary>
    public static async Task EnsureNotLockedAsync(
        IApplicationDbContext db, Guid jurisdictionId, string picklistType, CancellationToken cancellationToken)
    {
        if (await db.JurisdictionPicklists.AsNoTracking()
                .AnyAsync(l => l.JurisdictionId == jurisdictionId && l.PicklistType == picklistType && l.Locked, cancellationToken))
            throw new DomainException(LockedCode,
                $"Your region has locked the {PicklistAdminMetadata.GetDisplayName(picklistType)} list, so every agency uses the same items. "
                + "Ask your region's administrator to change it.");
    }

    /// <summary>
    /// The first items of a list an agency has none of, added to <paramref name="db"/> and not saved: the region's where it
    /// publishes the list, else the product's defaults for the agency's state. Returns how many.
    /// </summary>
    /// <param name="list">The region's list of the type, or null when it publishes none.</param>
    public static int Start(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string picklistType,
        IReadOnlyList<(string Value, string Label)> defaults, StateProfile state, JurisdictionPicklist? list)
    {
        if (list is null or { IsDeleted: true })
        {
            var place = 0;
            foreach (var (value, label) in defaults)
                db.PicklistItems.Add(new PicklistItem(jurisdictionId, agencyId, picklistType, value, label, place++, isSystemDefault: true));
            return place;
        }

        var plan = RegionPicklistPlan.For(RegionList.Of(list), value => PicklistDefaults.IsForState(picklistType, value, state), defaults, [], new Dictionary<Guid, PicklistCopyState>());
        Add(db, jurisdictionId, agencyId, picklistType, plan.Added);
        return plan.Added.Count;
    }

    /// <summary>Adds the region's items to the agency's list, each with the record of what it was given.</summary>
    public static void Add(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string picklistType, IReadOnlyList<RegionListItem> items)
    {
        var known = PicklistDefaults.For(picklistType).Select(d => d.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var given in items)
        {
            var item = new PicklistItem(
                jurisdictionId, agencyId, picklistType, given.Value, given.Label, given.SortOrder, isSystemDefault: known.Contains(given.Value));
            db.PicklistItems.Add(item);
            db.JurisdictionPicklistCopies.Add(new JurisdictionPicklistCopy(
                jurisdictionId, agencyId, picklistType, item.Id, new PicklistCopyState(given.Label, given.SortOrder, given.IsActive)));
        }
    }

    /// <summary>
    /// What each of <paramref name="lists"/>, by type, does to the list of each of <paramref name="agencies"/>, changing
    /// nothing. The agencies are of the jurisdiction named, which is the signed-in user's.
    /// </summary>
    public static async Task<IReadOnlyDictionary<(string Type, Guid AgencyId), RegionPicklistPlan>> PlanAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> agencies, IReadOnlyDictionary<string, RegionList> lists,
        CancellationToken cancellationToken)
    {
        var plans = new Dictionary<(string, Guid), RegionPicklistPlan>();
        if (agencies.Count == 0 || lists.Count == 0)
            return plans;
        var types = lists.Keys.ToList();
        var settings = await AgencySettings.ReadAgenciesAsync(
            db, agencies, [ConfigurationKeys.AgencyState], anyJurisdiction: false, cancellationToken);
        var items = (await db.PicklistItems.AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId && agencies.Contains(p.AgencyId) && types.Contains(p.PicklistType))
                .ToListAsync(cancellationToken))
            .ToLookup(p => (p.PicklistType, p.AgencyId));
        var copies = (await db.JurisdictionPicklistCopies.AsNoTracking()
                .Where(c => c.JurisdictionId == jurisdictionId && agencies.Contains(c.AgencyId) && types.Contains(c.PicklistType))
                .ToListAsync(cancellationToken))
            .ToLookup(c => (c.PicklistType, c.AgencyId));
        foreach (var type in types)
            foreach (var agency in agencies)
                plans.Add((type, agency), Plan(type, lists[type], settings.For(jurisdictionId, agency).State, items[(type, agency)], copies[(type, agency)]));
        return plans;
    }

    /// <summary>The plan for one agency's stored list.</summary>
    public static RegionPicklistPlan Plan(
        string picklistType, RegionList region, StateProfile state, IEnumerable<PicklistItem> items, IEnumerable<JurisdictionPicklistCopy> copies) =>
        RegionPicklistPlan.For(
            region, value => PicklistDefaults.IsForState(picklistType, value, state), PicklistDefaults.For(picklistType, state),
            [
                .. items.OrderBy(i => i.SortOrder).ThenBy(i => i.Value, StringComparer.Ordinal)
                    .Select(i => new AgencyListItem(i.Id, i.Value, i.Label, i.SortOrder, i.IsActive, i.CannotBeSwitchedOff)),
            ],
            copies.ToDictionary(c => c.PicklistItemId, c => c.State));
}

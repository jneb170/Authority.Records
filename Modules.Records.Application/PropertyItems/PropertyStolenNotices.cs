using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.PropertyItems;

/// <summary>
/// D10: the agencies that tell their neighbours they reported an item stolen. Another agency in the
/// jurisdiction whose <see cref="ConfigurationKeys.PropertyStolenNotice"/> is
/// <see cref="PropertyStolenNoticeModes.AgencyName"/> is named while it holds a Stolen involvement on
/// the item with no Recovered involvement linked after it. Only the agency's name is given: never the
/// report, its number, date, owner, value or remarks. The viewer's own agency is never named (its
/// reports are its own to read), and an agency with the setting off is never named.
/// </summary>
internal static class PropertyStolenNotices
{
    /// <summary>The agency names to show on each item, for the viewer's agency; items with none are left out.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> ForItemsAsync(
        IApplicationDbContext db,
        ICaseAssigneeDirectory directory,
        IReadOnlyCollection<Guid> itemIds,
        Guid viewerAgencyId,
        CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();

        // Agencies that switched the notice on. Settings are per agency but readable in the
        // jurisdiction (the jurisdiction filter stays on).
        var noticing = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.Key == ConfigurationKeys.PropertyStolenNotice && c.AgencyId != viewerAgencyId)
            .Select(c => new { c.AgencyId, c.Value })
            .ToListAsync(cancellationToken);
        var agencies = noticing
            .Where(c => PropertyStolenNoticeModes.Resolve(c.Value) == PropertyStolenNoticeModes.AgencyName)
            .Select(c => c.AgencyId)
            .ToHashSet();
        if (agencies.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();

        // Their current Stolen and Recovered involvements on these items. The agency filter is
        // lifted for this yes-or-no only: nothing but the agency id and the time leaves the query.
        var roles = await db.PicklistItems.AsNoTracking()
            .Where(p => agencies.Contains(p.AgencyId) && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                        && (p.Value == NibrsCodes.LossStolen || p.Value == NibrsCodes.LossRecovered))
            .Select(p => new { p.Id, p.Value })
            .ToListAsync(cancellationToken);
        if (roles.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();
        var roleIds = roles.Select(r => r.Id).ToList();
        var stolenRoleIds = roles.Where(r => r.Value == NibrsCodes.LossStolen).Select(r => r.Id).ToHashSet();

        var involvements = await db.PropertyInvolvements.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(x => itemIds.Contains(x.PropertyItemId) && agencies.Contains(x.AgencyId) && roleIds.Contains(x.RoleId))
            .Select(x => new { x.PropertyItemId, x.AgencyId, x.RoleId, x.LinkedAtUtc })
            .ToListAsync(cancellationToken);

        var reporting = involvements
            .GroupBy(x => (x.PropertyItemId, x.AgencyId))
            .Where(g =>
            {
                var lastTheft = g.Where(x => stolenRoleIds.Contains(x.RoleId)).Select(x => (DateTime?)x.LinkedAtUtc).Max();
                var lastRecovery = g.Where(x => !stolenRoleIds.Contains(x.RoleId)).Select(x => (DateTime?)x.LinkedAtUtc).Max();
                return lastTheft is { } theft && (lastRecovery is not { } recovery || recovery < theft);
            })
            .Select(g => g.Key)
            .ToList();
        if (reporting.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();

        var names = new Dictionary<Guid, string>();
        foreach (var agencyId in reporting.Select(r => r.AgencyId).Distinct())
            names[agencyId] = await directory.GetAgencyNameAsync(agencyId, cancellationToken) ?? "Another agency";

        return reporting
            .GroupBy(r => r.PropertyItemId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(r => names[r.AgencyId]).Order(StringComparer.Ordinal).ToList());
    }
}

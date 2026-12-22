using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests;

/// <summary>
/// When the offenses an arrest is for happened, for the juvenile test only (post-MVP item 5): a person arrested as an adult may
/// be charged with what they did as a child, and no linked incident need say so. As every read that only decides, it is never shown.
/// </summary>
internal static class ArrestOffenseDates
{
    /// <summary>The earliest offense date on each arrest that has one. The caller has decided which arrests it may ask about.</summary>
    public static async Task<IReadOnlyDictionary<Guid, DateTime>> EarliestAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
    {
        if (arrestIds.Count == 0)
            return new Dictionary<Guid, DateTime>();
        var dates = await db.ArrestChargeLinks.AsNoTracking()
            .Where(l => arrestIds.Contains(l.ArrestId) && l.OffenseDate != null)
            .GroupBy(l => l.ArrestId)
            .Select(g => new { ArrestId = g.Key, Earliest = g.Min(l => l.OffenseDate) })
            .ToListAsync(cancellationToken);
        return dates.ToDictionary(d => d.ArrestId, d => d.Earliest!.Value.ToDateTime(TimeOnly.MinValue));
    }
}

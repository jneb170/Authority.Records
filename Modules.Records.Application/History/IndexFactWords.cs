using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// How the picklist items and the locations in a fact read on the day it is written (roadmap 1.29, D2), so that renaming one changes no history. For the
/// store alone: a location is written as it is recorded, a protected victim's home too, as a report's copy of a person is, and whoever shows a fact has
/// to withhold it as it withholds the location.
/// </summary>
public static class IndexFactWords
{
    /// <summary>A removed item or location still has its words, and background work saves names of every jurisdiction: each query says which.</summary>
    private static readonly string[] Past = [QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency];

    /// <summary>The words of a location that is at hand, not saved yet or changed by the same save.</summary>
    public static string? Of(Location location) => LocationAddressText.Format(location, PlaceWords.AsRecorded);

    /// <summary>The words of each of <paramref name="items"/> and <paramref name="locations"/> that is there, deleted ones too.</summary>
    public static async Task<Dictionary<Guid, string>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> jurisdictionIds, IReadOnlyCollection<Guid> items, IReadOnlyCollection<Guid> locations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var words = new Dictionary<Guid, string>();
        if (items.Count > 0)
            // Another agency's item too: a name is shared, and each agency has its own list.
            foreach (var item in await db.PicklistItems.IgnoreQueryFilters(Past).AsNoTracking()
                         .Where(p => jurisdictionIds.Contains(p.JurisdictionId) && items.Contains(p.Id))
                         .Select(p => new { p.Id, p.Label }).ToListAsync(cancellationToken))
                words[item.Id] = item.Label;
        if (locations.Count > 0)
            foreach (var location in await db.Locations.IgnoreQueryFilters(Past).AsNoTracking()
                         .Where(l => jurisdictionIds.Contains(l.JurisdictionId) && locations.Contains(l.Id)).ToListAsync(cancellationToken))
                if (Of(location) is { } text)
                    words[location.Id] = text;
        return words;
    }
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names;

/// <summary>
/// The name records that a seal alone keeps closed to a reader (roadmap 1.20 PR 10d; 3.3 D18, D25): every live record they are on is sealed, or was
/// until an order destroyed it (<see cref="RestrictedRecord.NameStillClosed"/>). Whoever holds every other category, and is told that such a name is
/// restricted, has been told of the seal; so where a page would say it of the name, it says what it says of the sealed record. A name that
/// another mark closes too, a child's on an ordinary record, stays "restricted", which says no more than that.
/// </summary>
internal static class NamesOnSealedRecords
{
    /// <summary>Those closed to the reader, of every agency; of <paramref name="among"/> alone when given.</summary>
    public static async Task<HashSet<Guid>> ClosedToAsync(
        IApplicationDbContext db, RecordAccess access, CancellationToken cancellationToken, IReadOnlyCollection<Guid>? among = null)
    {
        if (access.SeesEverySeal || access.SeesEveryName || among is { Count: 0 })
            return [];
        var seals = db.RestrictedRecords.SealsClosedTo(access, orNames: true);
        var rows = db.JuvenileOnlyNameRecords;
        var names = among is null ? rows : rows.Where(n => among.Contains(n.NameId));
        var bySeals = await names.Where(n => seals.Contains(n.RecordId)
                && !rows.Any(other => other.NameId == n.NameId && !other.RecordDeleted && !seals.Contains(other.RecordId)))
            .Select(n => n.NameId).Distinct().ToListAsync(cancellationToken);
        // One of them can be open to the reader all the same: by a deleted record they may see.
        return bySeals.Count == 0 ? [] : await AgencyScopeExtensions.HiddenNamesAsync(rows, access, bySeals, cancellationToken);
    }
}

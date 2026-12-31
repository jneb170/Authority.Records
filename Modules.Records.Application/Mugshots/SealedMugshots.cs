using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Mugshots;

/// <summary>
/// The photographs of sealed records (roadmap 1.20; 3.3 D18). A photograph is shared by the records it is linked to, an arrest and its
/// person's name record above all, and is served through any of them; one linked to a sealed record is served to the custodian of
/// records of that record's agency alone, whatever else it is linked to, and is never the photograph a name's lists show.
/// </summary>
internal static class SealedMugshots
{
    /// <summary>The photographs linked to a sealed record, of the caller's jurisdiction. Neither table has a filter that hides one.</summary>
    public static IQueryable<Guid> Ids(IApplicationDbContext db) =>
        db.MugshotLinks
            // Not a name's own mark (roadmap 1.20 PR 7b-4): it closes the name, photographs and all, only while nothing opens it, which the name's own rule says.
            .Where(l => db.RestrictedRecords.Any(r => r.RecordId == l.OwnerId && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0
                && r.RecordType != CourtOrders.NameRecord))
            .Select(l => l.MugshotId);

    /// <summary>Those among <paramref name="mugshotIds"/> the caller may not see: all that are linked to a sealed record, unless they are its custodian.</summary>
    public static async Task<HashSet<Guid>> HiddenAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> mugshotIds, CancellationToken cancellationToken)
    {
        if (SystemAccess.IsActive || mugshotIds.Count == 0)
            return [];
        var access = db.Access;
        if (access.SeesEverySeal)
            return [];
        var closed = db.RestrictedRecords.SealsClosedTo(access);
        return await db.MugshotLinks.Where(l => mugshotIds.Contains(l.MugshotId) && closed.Contains(l.OwnerId))
            .Select(l => l.MugshotId).ToHashSetAsync(cancellationToken);
    }
}

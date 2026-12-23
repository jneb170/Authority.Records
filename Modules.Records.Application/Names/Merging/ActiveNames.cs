using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging;

/// <summary>
/// A retired name's record number keeps resolving (LEITSC section 2): a report form opened before
/// a merge, or paperwork quoting the old number, still reaches the person. Commands that link a
/// report to a name go through here, so a link is never made to a retired record.
/// </summary>
internal static class ActiveNames
{
    /// <summary>The longest chain of merges followed (A into B, B into C ...).</summary>
    internal const int MaxChain = 10;

    /// <summary>
    /// The name, untracked, or the name it was merged into when it is retired; null when there is
    /// no such name in the jurisdiction (or it is deleted).
    /// </summary>
    /// <param name="keptOnRecord">
    /// True for a name a record already holds and keeps unchanged (a protection order's party saved again): it is found
    /// even when it is hidden from the caller (roadmap 1.3, D15), since keeping it shows them nothing. Never for a name the
    /// caller is choosing.
    /// </param>
    public static async Task<Name?> FindAsync(
        IApplicationDbContext db,
        Guid nameId,
        Guid jurisdictionId,
        CancellationToken cancellationToken,
        bool keptOnRecord = false)
    {
        var names = keptOnRecord ? db.Names.IgnoreQueryFilters([QueryFilterNames.Visibility]) : db.Names;
        var name = await names
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nameId && n.JurisdictionId == jurisdictionId, cancellationToken);

        for (var i = 0; name?.MergedIntoNameId is { } survivorId && i < MaxChain; i++)
        {
            name = await names
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == survivorId && n.JurisdictionId == jurisdictionId, cancellationToken);
        }

        return name is { IsRetired: false } ? name : null;
    }
}

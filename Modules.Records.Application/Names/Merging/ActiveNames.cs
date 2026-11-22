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
    private const int MaxChain = 10;

    /// <summary>
    /// The name, untracked, or the name it was merged into when it is retired; null when there is
    /// no such name in the jurisdiction (or it is deleted).
    /// </summary>
    public static async Task<Name?> FindAsync(
        IApplicationDbContext db,
        Guid nameId,
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        var name = await db.Names
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nameId && n.JurisdictionId == jurisdictionId, cancellationToken);

        for (var i = 0; name?.MergedIntoNameId is { } survivorId && i < MaxChain; i++)
        {
            name = await db.Names
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == survivorId && n.JurisdictionId == jurisdictionId, cancellationToken);
        }

        return name is { IsRetired: false } ? name : null;
    }
}

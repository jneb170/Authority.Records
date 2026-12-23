using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// Which property the agency's reports record as stolen (roadmap 1.11, D2 and D18), on whichever of them. What a report records as recovered was
/// stolen before it was: from another agency's victim, that report is the only one here that says so.
/// </summary>
internal static class EvidenceStolenProperty
{
    /// <summary>Those of <paramref name="propertyItemIds"/> that any report of the agency lists as stolen or recovered.</summary>
    public static async Task<IReadOnlySet<Guid>> AmongAsync(
        IApplicationDbContext db, Guid agencyId, IEnumerable<Guid> propertyItemIds, CancellationToken cancellationToken)
    {
        var ids = propertyItemIds.Distinct().ToList();
        var stolenRoles = db.PicklistItems
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                && (p.Value == NibrsCodes.LossStolen || p.Value == NibrsCodes.LossRecovered))
            .Select(p => p.Id);
        return (await db.PropertyInvolvements.AsNoTracking()
            .Where(x => x.AgencyId == agencyId && ids.Contains(x.PropertyItemId) && stolenRoles.Contains(x.RoleId))
            .Select(x => x.PropertyItemId)
            .ToListAsync(cancellationToken)).ToHashSet();
    }
}

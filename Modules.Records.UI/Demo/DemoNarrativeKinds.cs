using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The kind a seeded narrative is given (post-MVP item 12): the one a form would start with for that record
/// (<see cref="NarrativeKinds.StartingValue"/>), from the list of the agency the record belongs to. Null where the agency has
/// that item switched off or the record has no starting kind, and the narrative is then seeded with none.
/// </summary>
internal static class DemoNarrativeKinds
{
    public static async Task<Guid?> ForAsync(AppDbContext db, string ownerType, Guid ownerId, bool supplement = false)
    {
        if (NarrativeKinds.StartingValue(ownerType, supplement) is not { } value)
            return null;
        var agencyId = ownerType == NarrativeOwnerTypes.Arrest
            ? await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == ownerId).Select(a => (Guid?)a.AgencyId).FirstOrDefaultAsync()
            : await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == ownerId).Select(i => (Guid?)i.AgencyId).FirstOrDefaultAsync();
        return agencyId is null
            ? null
            : await db.PicklistItems.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.NarrativeKind && p.Value == value && p.IsActive)
                .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
    }
}

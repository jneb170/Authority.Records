using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// Loads what <see cref="NameMatchKeyReadModel.KeysFor"/> needs: names with their aliases,
/// additional dates of birth and identifiers, and the identifier types coded SID. Shared by the
/// key projector and the read-model rebuild, so both build the same keys.
/// </summary>
internal static class NameMatchKeyLoader
{
    /// <summary>
    /// Names with the detail rows their match keys come from. A name has a handful of each, so
    /// one joined query is cheaper than three round trips.
    /// </summary>
    public static IQueryable<Name> WithMatchDetail(this IQueryable<Name> names) =>
        names
            .Include(n => n.Aliases)
            .Include(n => n.AdditionalDatesOfBirth)
            .Include(n => n.Identifiers);

    /// <summary>
    /// Every identifier type picklist item in the jurisdiction coded SID. Picklists belong to an
    /// agency and names to the jurisdiction, so a name's identifiers can use any agency's item.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> StateIdTypeIdsAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        CancellationToken cancellationToken) =>
        await db.PicklistItems
            .AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId
                        && p.PicklistType == PicklistTypes.NameIdentifierType
                        && p.Value == NameMatchKeyReadModel.StateIdTypeCode)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
}

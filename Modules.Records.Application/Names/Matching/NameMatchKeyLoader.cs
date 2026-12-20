using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// Loads what <see cref="NameMatchKeyReadModel.KeysFor"/> needs: names with their aliases,
/// additional dates of birth, identifiers and addresses, and the picklist items they are keyed by
/// (<see cref="NameMatchKeyTypes"/>). Shared by the key projector, the read-model rebuild and the
/// organization keys' backfill, so all build the same keys.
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
            .Include(n => n.Identifiers)
            .Include(n => n.Addresses); // an organization's premises rows (roadmap 1.13, D10)

    /// <summary>The picklist items of the jurisdiction the keys read (<see cref="NameMatchKeyTypes"/>).</summary>
    public static async Task<NameMatchKeyTypes> TypesAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        CancellationToken cancellationToken) =>
        new(await StateIdTypeIdsAsync(db, jurisdictionId, cancellationToken),
            await OrganizationIdentifierTypesAsync(db, jurisdictionId, cancellationToken),
            await PremisesTypeIdsAsync(db, jurisdictionId, cancellationToken));

    /// <summary>
    /// Every identifier type picklist item in the jurisdiction holding one of the four organization identifier values, in any
    /// letter case (roadmap 1.13, D8), by its code as <see cref="OrganizationIdentifierTypes.All"/> spells it.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> OrganizationIdentifierTypesAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        // PostgreSQL compares case-sensitively, so both sides are upper-cased.
        var values = OrganizationIdentifierTypes.All.Select(v => v.ToUpperInvariant()).ToList();
        var items = await db.PicklistItems
            .AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId
                        && p.PicklistType == PicklistTypes.NameIdentifierType
                        && values.Contains(p.Value.Trim().ToUpper()))
            .Select(p => new { p.Id, p.Value })
            .ToListAsync(cancellationToken);
        return items
            .Select(i => (i.Id, Code: OrganizationIdentifierTypes.Canonical(i.Value)))
            .Where(i => i.Code is not null)
            .ToDictionary(i => i.Id, i => i.Code!);
    }

    /// <summary>
    /// Every address type picklist item in the jurisdiction holding the premises value in any letter case (roadmap 1.13, D7,
    /// as <c>PicklistItem.IsAlwaysOn</c> reads it), switched off or not: a row keeps the type it was saved with.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> PremisesTypeIdsAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        var premises = NameAddressTypes.Premises.ToUpperInvariant();
        return await db.PicklistItems
            .AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId
                        && p.PicklistType == PicklistTypes.NameAddressType
                        && p.Value.Trim().ToUpper() == premises)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);
    }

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

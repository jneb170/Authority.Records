using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Narratives;

/// <summary>
/// The kind a narrative is given (post-MVP item 12): an item of the <see cref="PicklistTypes.NarrativeKind"/> list of the agency
/// whose record the narrative is on. A narrative has no agency of its own, so the agency is its owner's (an incident, an arrest and
/// a citation each belong to one). The kind is stored as the item's id and never guessed: none stays none.
/// </summary>
internal static class NarrativeKindChoice
{
    /// <summary>What a kind that is not offered is refused with, on the request's <c>KindId</c>, so a form shows it on the field.</summary>
    public const string NotOffered = "That kind of narrative is not an active choice in this agency's list.";

    /// <summary>The agency a record that has narratives belongs to, deleted or not; null for one that is not there.</summary>
    public static async Task<Guid?> AgencyOfOwnerAsync(IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var agencies = ownerType switch
        {
            NarrativeOwnerTypes.Incident => db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(i => i.Id == ownerId).Select(i => i.AgencyId),
            NarrativeOwnerTypes.Arrest => db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(a => a.Id == ownerId).Select(a => a.AgencyId),
            NarrativeOwnerTypes.Citation => db.Citations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(c => c.Id == ownerId).Select(c => c.AgencyId),
            _ => null,
        };
        if (agencies is null)
            return null;
        return await agencies.Select(id => (Guid?)id).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The agencies of every record a narrative is on: one, while a narrative has one owner.</summary>
    public static async Task<IReadOnlyList<Guid>> AgenciesOfNarrativeAsync(IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        var owners = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId)
            .Select(l => new { l.OwnerType, l.OwnerId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var agencies = new List<Guid>();
        foreach (var owner in owners)
            if (await AgencyOfOwnerAsync(db, owner.OwnerType, owner.OwnerId, cancellationToken) is { } agencyId && !agencies.Contains(agencyId))
                agencies.Add(agencyId);
        return agencies;
    }

    /// <summary>
    /// Refuses a kind the writer could not have chosen: not an item of the list, another agency's, or one switched off. The kind
    /// the narrative already has is kept whatever became of its item, so saving the text never asks for another.
    /// </summary>
    /// <param name="field">The request property named in the refusal.</param>
    public static async Task EnsureOfferedAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> agencyIds, Guid? chosen, Guid? stored, string field, CancellationToken cancellationToken)
    {
        if (chosen is not { } id || id == stored)
            return;
        if (!await db.PicklistItems.AsNoTracking().AnyAsync(
                p => p.Id == id && agencyIds.Contains(p.AgencyId) && p.PicklistType == PicklistTypes.NarrativeKind && p.IsActive, cancellationToken))
            throw new ValidationException([new ValidationFailure(field, NotOffered)]);
    }

    /// <summary>What the lists call each of these kinds now, switched-off items too: a narrative keeps showing an item that is off.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> LabelsAsync(IApplicationDbContext db, IEnumerable<Guid?> kindIds, CancellationToken cancellationToken)
    {
        var ids = kindIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();
        return await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => ids.Contains(p.Id) && p.PicklistType == PicklistTypes.NarrativeKind)
            .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
    }

    /// <summary>
    /// The heading of a narrative on a print or in a filing packet: the kind in place of the word "Narrative", and "Supplement"
    /// first for a supplement. With no kind it reads as it did before kinds existed.
    /// </summary>
    public static string Heading(bool isSupplement, string? kind) => (isSupplement, kind) switch
    {
        (true, null) => "Supplement",
        (true, _) => $"Supplement, {kind}",
        (false, null) => "Narrative",
        (false, _) => kind!,
    };
}

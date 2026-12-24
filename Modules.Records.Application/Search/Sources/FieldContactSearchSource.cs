using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Field contacts by their record number only (roadmap 1.17, D22), the one number a contact has, through the read model's
/// <c>WhereVisibleTo</c> (agency, module, restrictions, seals, read scope, grants); deleted contacts are left out for everyone, as
/// deleted reports are (1.14 D8): the list finds them for those who may see them. No person, vehicle, place, legal basis or
/// narrative of a contact is searched or shown (D9), nor whether anyone on it is hidden from the reader, so a row needs no
/// pseudonym rule. A contact is found by its people, vehicles and place through the contact search, audited as such.
/// </summary>
internal sealed class FieldContactSearchSource : ISearchSource
{
    public string Kind => SearchKinds.FieldContact;

    public bool IsReadable(RecordAccess access) => access.CanReadFieldContacts && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        if (context.Term.RecordNumber is not { } number)
            return [];
        var jurisdictionId = context.JurisdictionId;
        return await context.Db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => r.JurisdictionId == jurisdictionId && r.RecordNumber == number && !r.IsDeleted)
            .OrderBy(r => r.Id)
            .Select(r => r.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var db = context.Db;
        var rows = await db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { Contact = r, Reason = db.PicklistItems.Where(p => p.Id == r.ReasonId).Select(p => p.Label).FirstOrDefault() })
            .ToDictionaryAsync(r => r.Contact.Id, cancellationToken);
        var stopReasons = context.Settings.State.StopDataCodes?.Reasons ?? [];
        var reviewMode = FieldContactRules.ReviewMode(context.Settings);
        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(row =>
            {
                var r = row.Contact;
                // A stop's stop data gives its reason (1.17 A7 a), as in the contacts' list.
                var reason = StopDataCodes.Label(stopReasons, r.StopReason) ?? row.Reason;
                var kind = FieldContactKinds.Label(Enum.Parse<FieldContactKind>(r.Kind));
                return new SearchResultItemDto(
                    Kind,
                    r.Id,
                    r.RecordNumber,
                    ReportNumberMatch.Title(null, r.RecordNumber),
                    string.IsNullOrWhiteSpace(reason) ? [kind] : [kind, reason],
                    // The day where it happened, by the offset kept with it, not the UTC one.
                    DateOnly.FromDateTime(r.ContactedAtUtc.AddMinutes(r.ContactedAtOffsetMinutes)),
                    FieldContactRules.Standing(
                        Enum.Parse<FieldContactStatus>(r.ContactStatus), r.ReviewedAtUtc is not null, FieldContactRules.AwaitsReview(r, reviewMode)),
                    "Record number");
            })
            .ToList();
    }
}

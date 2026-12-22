using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Arrests by number only (roadmap 1.14, D8): the record number and the arrest number, and exactly, whatever the spaces and hyphens,
/// the booking number, the state tracking number (TRN) and the state ID number (post-MVP item 5), through the read model's
/// <c>WhereVisibleTo</c> (agency, restrictions including Juvenile, read scope, grants). The arrestee is not shown (D9).
/// Ranked exact, prefix, contains, then newest. An arrest found by its state ID number, which names a person, has the audit row
/// keep the term only as its token.
/// </summary>
internal sealed class ArrestSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Arrest;

    public bool IsReadable(RecordAccess access) => access.CanReadArrests && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var (jurisdictionId, number) = (context.JurisdictionId, m.RecordNumber);
        // Read by themselves: inside the OR below they would keep the database from its indexes over the other numbers.
        var found = await NumbersAsync(context, null, cancellationToken);
        var numbered = found.Select(n => n.ArrestId).ToList();
        var query = context.Db.ArrestReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => r.JurisdictionId == jurisdictionId);
        query = m.RecordNumberOnly
            ? query.Where(r => r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
            : query.Where(r => (r.JurisdictionId == jurisdictionId && r.RecordNumber == number)
                               || EF.Functions.Like(r.ArrestNum.ToLower(), m.Pattern, SearchText.Escape)
                               || numbered.Contains(r.Id));
        var ids = await query
            .OrderBy(r => r.RecordNumber == number || r.ArrestNum.ToLower() == m.Exact || numbered.Contains(r.Id) ? 0
                : EF.Functions.Like(r.ArrestNum.ToLower(), m.Prefix, SearchText.Escape) ? 1
                : 2)
            .ThenByDescending(r => r.RecordNumber)
            .Select(r => r.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
        // Here, not with the rows: a page past the last shows none, and its term is the same number.
        if (found.Any(n => n.ByStateId && ids.Contains(n.ArrestId)))
            AuditScope.Current?.WithholdTypedCriteria();
        return ids;
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var m = ReportNumberMatch.For(context.Term);
        var rows = await context.Db.ArrestReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.RecordNumber, r.ArrestNum, r.ArrestedAt, r.Status })
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        var numbered = (await NumbersAsync(context, rows.Keys.ToList(), cancellationToken)).ToDictionary(n => n.ArrestId);
        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r => new SearchResultItemDto(
                Kind,
                r.Id,
                r.RecordNumber,
                ReportNumberMatch.Title(r.ArrestNum, r.RecordNumber),
                [],
                DateOnly.FromDateTime(r.ArrestedAt),
                r.Status,
                r.RecordNumber != m.RecordNumber && SearchText.Lower(r.ArrestNum) != m.Exact && numbered.TryGetValue(r.Id, out var by)
                    ? by.MatchedOn
                    : m.MatchedOn(r.RecordNumber, ("Arrest number", r.ArrestNum))))
            .ToList();
    }

    /// <summary>An arrest whose booking or state number is the term.</summary>
    private sealed record Numbered(Guid ArrestId, string MatchedOn, bool ByStateId);

    /// <summary>
    /// The agency's arrests that carry the term as a booking number, state tracking number or state ID number; the caller asks
    /// for those the reader may see. A number holds a digit, and no term under three letters and digits is asked (D3).
    /// </summary>
    /// <param name="among">The arrests to ask of; null for all of them.</param>
    private static async Task<IReadOnlyList<Numbered>> NumbersAsync(
        SearchContext context, IReadOnlyList<Guid>? among, CancellationToken cancellationToken)
    {
        var term = ArrestTrackingRules.SearchForm(context.Term.Token);
        if (term is not { Length: >= SearchTermReader.MinimumCharacters } || !term.Any(char.IsAsciiDigit))
            return [];
        var rules = context.Settings.State.ArrestTracking;
        var stateId = rules.StateIdSearchForm(context.Term.Token);
        var agencyId = context.Access.AgencyId;
        var numbers = context.Db.ArrestTrackings.AsNoTracking().Where(t => t.AgencyId == agencyId);
        if (among is not null)
            numbers = numbers.Where(t => among.Contains(t.ArrestId));
        // As ArrestTrackingRules.SearchForm writes them.
        var found = await numbers
            .Select(t => new
            {
                t.ArrestId,
                ByBooking = t.BookingNumber != null && t.BookingNumber.Replace(" ", "").Replace("-", "").ToUpper() == term,
                ByNumber = t.StateTrackingNumber != null && t.StateTrackingNumber.Replace("-", "").ToUpper() == term,
                ByStateId = stateId != null && t.StateIdNumber != null && t.StateIdNumber.Replace("-", "").ToUpper() == stateId,
            })
            .Where(t => t.ByBooking || t.ByNumber || t.ByStateId)
            .ToListAsync(cancellationToken);
        return [.. found.Select(t => new Numbered(
            t.ArrestId, t.ByBooking ? "Booking number" : t.ByNumber ? rules.NumberLabel : rules.StateIdLabel, t.ByStateId))];
    }
}

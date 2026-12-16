using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Persons and organizations (roadmap 1.14, D4, D5, D14): the name index's names of one type, through the one name
/// matcher (<see cref="NameSearchMatcher"/>, A8), so the box finds what the Names list finds. Read for a caller with
/// <c>name.read</c> in an agency, through <c>NameReadModels.WhereVisibleTo</c>, which keeps a juvenile-only name from a
/// caller who may see none of its records (D15 of 1.3); the jurisdiction and merges apply too, and the pseudonym rule of
/// every name lookup (D12, D13, A1: <see cref="NameSearchScreen"/>). Ranked: every word a key, then every word a start,
/// then sounds-like (persons, D5), then by last and first name. The row: the name, and for a person the date of birth,
/// sex and race, never an identifier (D9); for a holder, a protected victim's pseudonym beside the name.
/// </summary>
internal sealed class NameSearchSource(string kind, string nameType) : ISearchSource
{
    public string Kind => kind;

    /// <summary>
    /// With <c>name.read</c>, in an agency: who may see a protected victim's true name (D12, 1.27) is decided by the
    /// agency's pseudonyms, so a caller working in no agency gets no name group (A10), as no report group.
    /// </summary>
    public bool IsReadable(RecordAccess access) => access.CanReadNames && access.AgencyId != Guid.Empty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var (match, term) = Read(context);
        if (term.IsEmpty)
            return [];
        var query = Names(context).Matching(match, term, nameType);
        var rank = NameSearchMatcher.Rank(match, term, nameType);
        var ordered = rank is null ? query.OrderBy(n => n.LastOrBusinessName) : query.OrderBy(rank).ThenBy(n => n.LastOrBusinessName);
        return await ordered.ThenBy(n => n.FirstName).ThenBy(n => n.MiddleName).ThenBy(n => n.RecordNumber)
            .Select(n => n.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var (match, term) = Read(context);
        var soundsLike = NameSearchMatcher.IsSoundsLikeOnly(match, term, nameType) ?? (n => false);
        var db = context.Db;
        Expression<Func<NameReadModel, bool, Row>> make = (n, isSoundsLike) => new Row(
            n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth,
            db.PicklistItems.Where(p => p.Id == n.SexId).Select(p => p.Label).FirstOrDefault(),
            db.PicklistItems.Where(p => p.Id == n.RaceId).Select(p => p.Label).FirstOrDefault(),
            isSoundsLike);
        var projection = Expression.Lambda<Func<NameReadModel, Row>>(
            ReplacingExpressionVisitor.Replace(make.Parameters[1],
                ReplacingExpressionVisitor.Replace(soundsLike.Parameters[0], make.Parameters[0], soundsLike.Body), make.Body),
            make.Parameters[0]);

        var rows = await Names(context).Where(n => ids.Contains(n.Id)).Select(projection).ToDictionaryAsync(r => r.Id, cancellationToken);
        var shown = ids.Where(rows.ContainsKey).ToList();
        // A holder sees a protected victim's true name with the pseudonym beside it, as on the incident's screens, and the
        // view is recorded (D13); the pseudonym itself only where it is shown on a screen they can open (an incident they read).
        var pseudonyms = await context.Names.ShownAsync(shown, cancellationToken);
        return shown.Select(id => rows[id]).Select(r => new SearchResultItemDto(
            Kind, r.Id, r.RecordNumber, Title(r), Details(r), null, null, MatchedOn(term, r), r.SoundsLike,
            pseudonyms.TryGetValue(r.Id, out var victim) && victim.NameCell != PrintPseudonyms.NameWithheld ? victim.Pseudonym : null)).ToList();
    }

    private sealed record Row(
        Guid Id, long RecordNumber, string NameType, string Last, string? First, string? Middle, DateTime? DateOfBirth,
        string? Sex, string? Race, bool SoundsLike);

    private (NameMatchContext Match, NameSearchTerm Term) Read(SearchContext context)
    {
        var soundsLike = SearchSettings.Parse(context.Settings.Effective(ConfigurationKeys.SearchSoundsLike)) == SearchSettings.On;
        return (new NameMatchContext(context.Db, context.JurisdictionId, soundsLike, context.Today),
            NameSearchTerm.Read(context.Term.Token, context.Today));
    }

    /// <summary>
    /// The names of this type the caller may see (D15 through <c>WhereVisibleTo</c>), not merged away, without a protected
    /// victim the caller may not see the true name of (D12, by record id whatever reading matched): the one query both the
    /// matching ids and the rows are read from, so the count is what the rows show.
    /// </summary>
    private IQueryable<NameReadModel> Names(SearchContext context)
    {
        var jurisdictionId = context.JurisdictionId;
        return context.Names.Findable(context.Db.NameReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null && n.NameType == nameType));
    }

    private static string Title(Row r)
    {
        if (r.NameType == NameTypes.Business || string.IsNullOrWhiteSpace(r.First))
            return r.Last;
        return string.IsNullOrWhiteSpace(r.Middle) ? $"{r.Last}, {r.First}" : $"{r.Last}, {r.First} {r.Middle}";
    }

    private static List<string> Details(Row r)
    {
        var details = new List<string>();
        if (r.DateOfBirth is { } born)
            details.Add("Born " + born.ToString("M/d/yyyy", CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(r.Sex))
            details.Add(r.Sex);
        if (!string.IsNullOrWhiteSpace(r.Race))
            details.Add(r.Race);
        return details;
    }

    private static string MatchedOn(NameSearchTerm term, Row r)
    {
        if (term.RecordNumber == r.RecordNumber)
            return "Record number";
        if (r.SoundsLike)
            return "Sounds like";
        return term.Words.Count == 0 ? "Date of birth" : "Name";
    }
}

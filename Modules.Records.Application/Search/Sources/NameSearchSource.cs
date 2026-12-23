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
/// <para>
/// Organizations (D14 as 1.13 decided it, PR 6) are the name index's <c>Business</c> names, with no visibility rule of
/// their own: matched by their organization forms (1.13 D9, through the matcher), so "Walgreen Co." finds "Walgreens";
/// a closed one after the open ones of its rank (1.13 D5); narrowed by the type filter, if the search has one; and the
/// row carries the type and the closed date, never a contact, a premises or an identifier (D9: no ties).
/// </para>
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
        // A closed organization after the open ones it ranks with (1.13, D5): still found, as last year's victim is.
        Expression<Func<NameReadModel, bool>> closed = n => n.ClosedOn != null;
        var ordered = (rank, nameType == NameTypes.Business) switch
        {
            (null, false) => query.OrderBy(n => n.LastOrBusinessName),
            (null, true) => query.OrderBy(closed).ThenBy(n => n.LastOrBusinessName),
            (_, false) => query.OrderBy(rank).ThenBy(n => n.LastOrBusinessName),
            (_, true) => query.OrderBy(rank).ThenBy(closed).ThenBy(n => n.LastOrBusinessName),
        };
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
            isSoundsLike, n.OrganizationTypeCode, n.ClosedOn);
        var projection = Expression.Lambda<Func<NameReadModel, Row>>(
            ReplacingExpressionVisitor.Replace(make.Parameters[1],
                ReplacingExpressionVisitor.Replace(soundsLike.Parameters[0], make.Parameters[0], soundsLike.Body), make.Body),
            make.Parameters[0]);

        var rows = await Names(context).Where(n => ids.Contains(n.Id)).Select(projection).ToDictionaryAsync(r => r.Id, cancellationToken);
        var shown = ids.Where(rows.ContainsKey).ToList();
        // A holder sees a protected victim's true name with the pseudonym beside it, as on the incident's screens, and the
        // view is recorded (D13); the pseudonym itself only where it is shown on a screen they can open (an incident they read).
        var pseudonyms = await context.Names.ShownAsync(shown, cancellationToken);
        var organization = nameType == NameTypes.Business;
        return shown.Select(id => rows[id]).Select(r => new SearchResultItemDto(
            Kind, r.Id, r.RecordNumber, Title(r), Details(r), null, null, MatchedOn(term, r), r.SoundsLike,
            pseudonyms.TryGetValue(r.Id, out var victim) && victim.NameCell != PrintPseudonyms.NameWithheld ? victim.Pseudonym : null,
            organization ? r.OrganizationType : null, organization ? r.ClosedOn : null)).ToList();
    }

    private sealed record Row(
        Guid Id, long RecordNumber, string NameType, string Last, string? First, string? Middle, DateTime? DateOfBirth,
        string? Sex, string? Race, bool SoundsLike, string? OrganizationType, DateOnly? ClosedOn);

    private (NameMatchContext Match, NameSearchTerm Term) Read(SearchContext context)
    {
        var soundsLike = SearchSettings.Parse(context.Settings.Effective(ConfigurationKeys.SearchSoundsLike)) == SearchSettings.On;
        return (new NameMatchContext(context.Db, context.JurisdictionId, soundsLike, context.Today, context.ClosedNameDetails),
            NameSearchTerm.Read(context.Term.Token, context.Today));
    }

    /// <summary>
    /// The names of this type the caller may see (D15 through <c>WhereVisibleTo</c>), not merged away, without a protected
    /// victim the caller may not see the true name of (D12, by record id whatever reading matched), and for organizations
    /// those of the type filter's type (1.14 PR 6): the one query both the matching ids and the rows are read from, so the
    /// count is what the rows show.
    /// </summary>
    private IQueryable<NameReadModel> Names(SearchContext context)
    {
        var jurisdictionId = context.JurisdictionId;
        return context.Names.Findable(OfTheFilteredType(context, context.Db.NameReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null && n.NameType == nameType)));
    }

    /// <summary>For organizations, those of the search's type filter, if it has one (1.14 PR 6); every other kind as it is.</summary>
    private IQueryable<NameReadModel> OfTheFilteredType(SearchContext context, IQueryable<NameReadModel> names)
    {
        if (nameType != NameTypes.Business)
            return names;
        if (context.OrganizationType is { } type)
            return names.Where(n => n.OrganizationTypeCode == type);
        return context.OrganizationTypeNotRecorded ? names.Where(n => n.OrganizationTypeCode == null) : names;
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

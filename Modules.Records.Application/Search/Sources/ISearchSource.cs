using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Release.Pseudonyms;

using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// One group of the search (roadmap 1.14, D1): which kind it answers, whether the caller reads that kind, and the two
/// queries it runs, the matching ids best first and then the rows of the ids shown (D15; the location group also reads
/// the direction and street-type items a word names first and the labels of its rows, and the vehicle group the
/// agency's make items its words name first and the make labels of its rows). Every visibility rule of
/// the kind is in <see cref="MatchAsync"/>'s query, before ranking and counting, so a record the caller may not see is
/// neither listed nor counted. The handler's loop over <see cref="SearchSources.For"/> (the groups in order, the
/// reports first for a number) is the only place that decides which run.
/// </summary>
internal interface ISearchSource
{
    /// <summary>One of <see cref="SearchKinds"/>.</summary>
    string Kind { get; }

    /// <summary>Whether the caller reads this kind (its type's read, its module on): a group they do not read is not run.</summary>
    bool IsReadable(RecordAccess access);

    /// <summary>The ids of the records matching the term, best first, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken);

    /// <summary>The rows of <paramref name="ids"/> (all of them visible: they come from <see cref="MatchAsync"/>), in their order.</summary>
    Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken);
}

/// <summary>
/// What every source reads: the handler's context, the caller's access taken once, the jurisdiction and the term, and for
/// the name groups the pseudonym rule decided once (D12, D13: <see cref="NameSearchScreen"/>; one that lists no name when
/// no name group runs). <paramref name="OrganizationType"/> (a stored <see cref="OrganizationTypes"/> code) or
/// <paramref name="OrganizationTypeNotRecorded"/> narrows the organizations group alone (1.14 PR 6).
/// <paramref name="PlaceNames"/> is the same rule for the location group's match on a place's names (roadmap 1.12 PR 4).
/// <paramref name="ClosedNameDetails"/> are the details of names closed to the caller, read once for the name groups (3.3 D18).
/// </summary>
internal sealed record SearchContext(
    IApplicationDbContext Db,
    ICurrentUserContext User,
    RecordAccess Access,
    Guid JurisdictionId,
    SearchTerm Term,
    AgencySettings Settings,
    DateOnly Today,
    NameSearchScreen Names,
    PlaceNameScreen PlaceNames,
    string? OrganizationType,
    bool OrganizationTypeNotRecorded,
    IReadOnlyList<Guid> ClosedNameDetails);

/// <summary>The sources, in the order D2 shows their groups for a term that is not a number.</summary>
internal static class SearchSources
{
    public static readonly IReadOnlyList<ISearchSource> InOrder =
    [
        new NameSearchSource(SearchKinds.Person, NameTypes.Person),
        new NameSearchSource(SearchKinds.Organization, NameTypes.Business),
        new LocationSearchSource(),
        new VehicleSearchSource(),
        new PropertySearchSource(),
        new IncidentSearchSource(),
        new ArrestSearchSource(),
        new CitationSearchSource(),
        new FieldContactSearchSource(),
        new CaseSearchSource(),
    ];

    /// <summary>
    /// The sources in the order their groups are shown for this term: the reports first for a number (D2). A plate, VIN or
    /// serial looks like a number too (every word holds a digit) and cannot be told from a report number by its shape, so
    /// it keeps D2's order; the vehicle and property groups follow the reports and locations, and a group that found
    /// nothing is not shown.
    /// </summary>
    public static IEnumerable<ISearchSource> For(SearchTerm term) => term.LooksLikeNumber
        ? InOrder.Where(s => SearchKinds.Reports.Contains(s.Kind)).Concat(InOrder.Where(s => !SearchKinds.Reports.Contains(s.Kind)))
        : InOrder;
}

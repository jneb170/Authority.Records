using MediatR;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Search;

/// <summary>The fixed bounds of a search (roadmap 1.14, A6): not settings, as the minimum term and the cap are not.</summary>
public sealed class SearchOptions
{
    /// <summary>How long a whole search may take, waiting for a read-model rebuild included, before it fails.</summary>
    public TimeSpan Budget { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Runs a search (roadmap 1.14, "The handler"): reads the term once, then each source the caller reads, in the order its
/// group is shown (D2), one after another on this handler's own context, each with two statements: the matching ids best
/// first, capped, and the rows of those shown (D15; the location and vehicle groups also read the picklist items a word
/// names first and the labels of their rows). The whole search has <see cref="SearchOptions.Budget"/>, and waits
/// within it for a rebuild of the read models to end (A6); either running out fails it, as a failing group does: never a
/// partial answer.
/// </summary>
public sealed class SearchAllHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IOptions<SearchOptions>? options = null,
    TimeProvider? time = null) : IRequestHandler<SearchAllQuery, SearchAllResult>
{
    /// <summary>The most results one kind lists (<see cref="ListPaging.MaxPageSize"/>): what one request can enumerate.</summary>
    public const int KindCap = ListPaging.MaxPageSize;

    private readonly TimeSpan _budget = options?.Value.Budget ?? new SearchOptions().Budget;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<SearchAllResult> Handle(SearchAllQuery request, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_budget);
        var jurisdictionId = tenant.GetJurisdictionId();

        var started = await WaitForRebuildAsync(jurisdictionId, budget.Token, cancellationToken);
        SearchAllResult result;
        try
        {
            result = await SearchAsync(request, jurisdictionId, budget.Token);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw SearchUnavailableException.TimedOut();
        }

        // A rebuild that began while the groups were read may be adding rows they did not find: "nothing found" could be
        // false, so the search fails rather than answer.
        if (RebuildReadModelsHandler.StartedCount(jurisdictionId) != started)
            throw SearchUnavailableException.Rebuilding();
        return result;
    }

    /// <summary>Waits, within the budget, for a rebuild of the jurisdiction to end; the rebuilds started by then.</summary>
    private static async Task<long> WaitForRebuildAsync(Guid jurisdictionId, CancellationToken budget, CancellationToken cancellationToken)
    {
        while (true)
        {
            var started = RebuildReadModelsHandler.StartedCount(jurisdictionId);
            var idle = RebuildReadModelsHandler.WhenIdleAsync(jurisdictionId);
            if (idle.IsCompleted)
                return started;
            try
            {
                await idle.WaitAsync(budget);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw SearchUnavailableException.Rebuilding();
            }
        }
    }

    private async Task<SearchAllResult> SearchAsync(SearchAllQuery request, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var settings = await AgencySettings.ReadAsync(db, access.AgencyId, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(_time.GetUtcNow().UtcDateTime, zone));
        var term = SearchTermReader.Read(request.Term, today);
        var sources = SearchSources.For(term)
            .Where(s => s.IsReadable(access) && (request.Kind is null || request.Kind == s.Kind))
            .ToList();
        // The pseudonym rule is decided once, and only when a group runs that finds a record by a name (D12): one that ran
        // without it would find none by it.
        var findsPlaces = sources.Any(s => s is LocationSearchSource) && !term.IsRecordNumberOnly;
        var names = findsPlaces || sources.Any(s => s is NameSearchSource)
            ? await ScreenPseudonyms.ForNameSearchAsync(db, user, cancellationToken, settings)
            : NameSearchScreen.NoName;
        var placeNames = findsPlaces
            ? await ScreenPseudonyms.ForPlaceNameSearchAsync(db, names, cancellationToken)
            : PlaceNameScreen.NoPlaceName;
        // The type as stored, whatever its letter case (the validator refused one that is no type).
        var context = new SearchContext(db, user, access, jurisdictionId, term, settings, today, names, placeNames,
            OrganizationTypes.Find(request.OrganizationType), request.OrganizationTypeNotRecorded,
            sources.Any(s => s is NameSearchSource)
                ? await ClosedNameDetails.IdsAsync(db, jurisdictionId, nameIds: null, cancellationToken)
                : []);

        // Without a kind each group shows the agency's number and says whether there are more (A9); with one, that group
        // is counted to the cap and paged.
        var perGroup = settings.EffectiveInt(ConfigurationKeys.SearchResultsPerGroup);
        var cap = request.Kind is null ? perGroup : KindCap;

        var groups = new List<SearchResultGroupDto>();
        var searched = new List<string>();
        foreach (var source in sources)
        {
            searched.Add(source.Kind);

            var ids = await source.MatchAsync(context, cap + 1, cancellationToken);
            if (ids.Count == 0)
                continue;
            var shown = request.Kind is null ? ids.Take(perGroup).ToList() : PageOf(ids.Take(cap).ToList(), request);
            var rows = shown.Count == 0 ? [] : await source.RowsAsync(context, shown, cancellationToken);
            groups.Add(new SearchResultGroupDto(source.Kind, rows, Math.Min(ids.Count, cap), ids.Count > cap));
        }

        return new SearchAllResult(groups, searched, request.PageNumber, request.PageSize);
    }

    /// <summary>The page asked for of a kind's ids, empty past the last (the page number has no upper bound).</summary>
    private static List<Guid> PageOf(List<Guid> ids, SearchAllQuery request)
    {
        var skip = (long)(request.PageNumber - 1) * request.PageSize;
        return skip >= ids.Count ? [] : ids.Skip((int)skip).Take(request.PageSize).ToList();
    }
}

using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Search;

namespace Modules.Records.UI.Api;

/// <summary>
/// The search across the indices and reports (roadmap 1.14, PR 4): one box that finds persons, organizations, locations,
/// vehicles, property, incidents, arrests, citations, field contacts and cases; the organizations group can be narrowed to a type (PR 6). A POST, because the term is what a person typed (#342),
/// so it needs the antiforgery token as every unsafe method does. The endpoint sends <see cref="SearchAllQuery"/> and
/// nothing else: the permission, the validator, the visibility rules, the pseudonym rule and the audit row are the
/// query's. One user runs at most <see cref="SearchesAtOncePerUser"/> searches at once (A6): a third is refused with
/// <c>search-busy</c> until one ends.
/// </summary>
public static class SearchApiEndpoints
{
    /// <summary>The rate limiter policy that holds a user to <see cref="SearchesAtOncePerUser"/> searches at once (A6).</summary>
    public const string ConcurrencyPolicy = "api-search";

    /// <summary>How many searches one user may have running at once (A6): a fixed bound, not a setting.</summary>
    public const int SearchesAtOncePerUser = 2;

    public static RouteGroupBuilder MapSearchApi(this RouteGroupBuilder api)
    {
        var search = api.MapGroup("/search").WithTags("Search");

        search.MapPost("/", (SearchRequest request, ISender sender, CancellationToken ct) => sender.Send(request.ToQuery(), ct))
            .RequireRateLimiting(ConcurrencyPolicy)
            .Produces<SearchAllResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Search persons, organizations, locations, vehicles, property, incidents, arrests, citations, field contacts and cases at once")
            .WithDescription(
                "Needs records.read. A POST so that the term never travels in a URL. The term is read once: a record or report "
                + "number, a plate, VIN or serial, a date of birth, a name (\"Last, First\", a year of birth, sounds-like), "
                + $"an address, or a vehicle's year, make and model. At most {SearchTermReader.MaxLength} "
                + $"characters and {SearchTermReader.MaxWords} words, and at least {SearchTermReader.MinimumCharacters} letters or "
                + "digits unless it is a number (400 validation, keyed Term). A kind you cannot read is not searched: its group is "
                + "absent and it is not in searchedKinds, which lists what \"nothing found\" covers. A record you may not open is "
                + "neither shown nor counted. Where the agency shows pseudonyms on screens (its PseudonymOnScreens setting), a "
                + "victim with a pseudonym in force is left out unless your records.pseudonym covers the incident, when the row "
                + "shows the true name with the pseudonym beside it. Without kind (one of "
                + string.Join(", ", SearchKinds.All) + ") "
                + "each group gives the agency's first rows (its SearchResultsPerGroup setting), count and countIsCapped (more "
                + $"than count matched); with kind, that group alone is paged: page (1-based; past the last is empty) and "
                + $"pageSize (default {ListPaging.DefaultPageSize}, at most {ListPaging.MaxPageSize}), counted up to "
                + $"{SearchAllHandler.KindCap}. An organization is matched without its legal-form and article words and by its "
                + "words without a final S (\"Walgreen Co.\" finds \"Walgreens #4412\"); its row carries organizationType (null when "
                + "not recorded) and closedOn, and a closed one follows the open ones it ranks with. organizationType (a code of "
                + "GET /names/organization-types) or organizationTypeNotRecorded narrows the Organization group alone, with that "
                + "kind or none (400 validation otherwise, and for both at once). A search is complete or it fails, never in part: "
                + "503 search-timeout after "
                + $"{new SearchOptions().Budget.TotalSeconds:0} seconds (add a word or search one kind), 503 search-rebuilding while the lists are rebuilt, 503 "
                + $"audit-unavailable when its audit row cannot be written. 429 search-busy while {SearchesAtOncePerUser} of your "
                + "searches are running, from any session: nothing is searched or recorded, so send it again once one ends.");

        return search;
    }
}

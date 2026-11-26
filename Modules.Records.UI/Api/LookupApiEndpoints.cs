using MediatR;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Picklists.Queries.GetPicklistTypes;

namespace Modules.Records.UI.Api;

/// <summary>
/// The lookups an incident form needs: the agency's picklists and its charge catalog. Each serves what the form's
/// pickers get, not what the admin pages browse: active items only, and only charges under the agency's own state's
/// law (the state gate is the query handler's, so no request can widen it).
/// </summary>
public static class LookupApiEndpoints
{
    public static RouteGroupBuilder MapLookupApi(this RouteGroupBuilder api)
    {
        var lookups = api.MapGroup("/").WithTags("Lookups");

        lookups.MapGet("/picklists", (ISender sender, CancellationToken ct) => sender.Send(new GetPicklistTypesQuery(), ct))
            .WithSummary("The picklist types");

        lookups.MapGet("/picklists/{type}", GetPicklistAsync)
            .WithSummary("The agency's active items in one picklist, in display order");

        lookups.MapGet("/charges", SearchChargesAsync)
            .WithSummary("Search the agency's active charges, as the charge picker does");

        return lookups;
    }

    private static Task<IReadOnlyList<PicklistItemDto>> GetPicklistAsync(string type, ISender sender, CancellationToken ct) =>
        sender.Send(new GetPicklistItemsQuery(type, ActiveOnly: true), ct);

    /// <param name="q">Words matched against the offense literal, statute, DPS offense code, NIBRS code and level.</param>
    /// <param name="citationEligibleOnly">Only charges a citation may carry.</param>
    /// <param name="effectiveOn">The offense date: charges in effect that day. Left out, the current list.</param>
    private static Task<IReadOnlyList<ChargeDto>> SearchChargesAsync(
        string? q, bool? citationEligibleOnly, DateOnly? effectiveOn, ISender sender, CancellationToken ct) =>
        sender.Send(new SearchChargesQuery(
            Term: q,
            IncludeInactive: false,
            CitationEligibleOnly: citationEligibleOnly ?? false,
            EffectiveOn: effectiveOn,
            IncludeHistorical: false,
            IncludeOtherStates: false), ct);
}

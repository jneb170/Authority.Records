using MediatR;
using Modules.Records.Application.Charges.Queries.GetChargeLabels;
using Modules.Records.Application.Charges.Queries.GetChargesInEffect;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Picklists.Queries.GetPicklistItemsByIds;
using Modules.Records.Application.Picklists.Queries.GetPicklistSetting;
using Modules.Records.Application.Picklists.Queries.GetPicklistTypes;

namespace Modules.Records.UI.Api;

/// <summary>
/// The lookups the record forms need: the agency's picklists and its charge catalog. The pickers' lists serve what the
/// forms' pickers get, not what the admin pages browse: active items only, and only charges under the agency's own
/// state's law (the state gate is the query handler's, so no request can widen it). Lookups by id name what a record
/// or a report already holds, whatever became of it since: a picklist item made inactive through
/// <c>/picklist-items</c>, as the record pages show it, and a saved report's charges, inactive, closed by a later state
/// list or of another state's law, through <c>/charges/labels</c>. Neither offers anything new to choose.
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

        lookups.MapGet("/picklists/{type}/setting", GetPicklistSettingAsync)
            .WithSummary("Whether the agency requires a value from this picklist on the record pages that use it");

        lookups.MapGet("/picklist-items", GetPicklistItemLabelsAsync)
            .WithSummary("The labels of the picklist items with these ids, inactive ones included, as an id-to-label map")
            .WithDescription("Repeat ids for each item (?ids=...&ids=...). Ids that are not a picklist item in your jurisdiction are left out.");

        lookups.MapGet("/charges", SearchChargesAsync)
            .WithSummary("Search the agency's active charges, as the charge picker does")
            .WithDescription("q is what an officer types: words, a statute and section (PC 31.03 or 31.03, matched on the section, "
                + "never 31.035), a code, a shorthand of the state's list or the agency's own (BMV), and optionally a value (theft 450). "
                + "In order: the statute or code typed exactly; what a shorthand finds; charges whose name has every word at the start "
                + "of a word; the rest. Within each, the charges the agency used most in the last 12 months (in steps, never a count), "
                + "then those it moved up, then the state's starting order, then those that cite a statute before those that cite none "
                + "(citesStatute false: no section, or a DPS generic Class C code such as X CLASS C), then by name. readableName is a "
                + "name easier to read than the state's literal, where there is one; offenseName stays what the record says. "
                + "suggestedForValue is the value typed, on the charge that grades it by value alone: a suggestion, since the statute "
                + "grades some cases without regard to value. notForValue is the value typed, on the charges of another grade where none "
                + "offered is for it. gradedByValue marks the charges of such a ladder. At most 100; when "
                + "more charges that cite a statute match, up to 20 places are kept for those that cite none.");

        lookups.MapGet("/charges/in-effect", GetChargesInEffectAsync)
            .WithSummary("Whether each of these charges was in effect on an offense date, by the rule a report's save applies")
            .WithDescription(
                "Repeat ids for each charge (?on=2024-06-15&ids=...&ids=...), 1 to 100 of them. A screen shows its " +
                "\"not in effect\" warning from this rather than from a charge's raw dates: a row of the first state " +
                "list the agency imported counts as in effect before that list's date. Charges outside the agency's " +
                "catalog are left out.");

        lookups.MapGet("/charges/labels", GetChargeLabelsAsync)
            .WithSummary("The names of the charges with these ids, as an id-to-name map, as a report names them")
            .WithDescription(
                "Repeat ids for each charge (?ids=...&ids=...), 1 to 100 of them. Needs charge.read. A name is the offense, with the " +
                "statute citation in brackets where the charge has one. Inactive charges, rows a later state list closed and rows " +
                "of another state's law are named too, so a saved report's charge filter reads as chosen; charges outside the " +
                "agency's catalog are left out.");

        return lookups;
    }

    private static Task<IReadOnlyList<PicklistItemDto>> GetPicklistAsync(string type, ISender sender, CancellationToken ct) =>
        sender.Send(new GetPicklistItemsQuery(type, ActiveOnly: true), ct);

    private static async Task<PicklistSettingResponse> GetPicklistSettingAsync(string type, ISender sender, CancellationToken ct) =>
        new(type, (await sender.Send(new GetPicklistSettingQuery(type), ct))?.IsRequired ?? false);

    /// <param name="ids">The picklist item ids, repeated.</param>
    private static Task<Dictionary<Guid, string>> GetPicklistItemLabelsAsync(Guid[]? ids, ISender sender, CancellationToken ct) =>
        sender.Send(new GetPicklistItemsByIdsQuery(ids ?? []), ct);

    /// <param name="ids">The charge ids, repeated.</param>
    private static Task<Dictionary<Guid, string>> GetChargeLabelsAsync(Guid[]? ids, ISender sender, CancellationToken ct) =>
        sender.Send(new GetChargeLabelsQuery(ids ?? []), ct);

    /// <param name="on">The offense date, in the agency's calendar.</param>
    /// <param name="ids">The charge ids, repeated.</param>
    private static Task<IReadOnlyList<ChargeInEffectDto>> GetChargesInEffectAsync(DateOnly on, Guid[]? ids, ISender sender, CancellationToken ct) =>
        sender.Send(new GetChargesInEffectQuery(on, ids ?? []), ct);

    /// <param name="q">
    /// What an officer types: words of the offense, a statute ("PC 31.03", "31.03(e)"), a code, the agency's or the state's
    /// shorthand ("BMV"), and optionally a value ("theft 450").
    /// </param>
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

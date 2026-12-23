using MediatR;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Picklists.Region;

namespace Modules.Records.UI.Api;

/// <summary>
/// The region's own settings (roadmap 3.11, D7, D8 and D15): the values every agency of the jurisdiction starts from, and
/// which of them are locked. Held by a jurisdiction admin (<c>jurisdiction.settings</c>), as setting up an agency is; an
/// agency's own Admin does not hold it. The jurisdiction is the caller's: nothing in a request can choose another. It shows
/// the names of the region's agencies and which value each uses, and nothing of their records. The picklists it publishes to them (D31) are here too.
/// </summary>
public static class RegionApiEndpoints
{
    public static RouteGroupBuilder MapRegionApi(this RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/region/settings").WithTags("Region");

        settings.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetRegionSettingsQuery(), ct))
            .WithSummary("Every setting the region can hold, with its value, its lock and which agencies use it")
            .WithDescription("value is the region's, null when it has none. lockMeans says what a lock on the setting does: Fixed (every agency "
                + "uses the region's value) or Limit (an agency may be stricter, never looser; stricter says which way that is). canLock is false for a setting of the "
                + "region alone. problem says why the setting's rules would refuse the stored value now (an old shortcut, still in use). agencies "
                + "lists the region's active agencies: use is Inherited (it has no value of its own), Own, or OwnLockedOut (it has one, kept but not used "
                + "while the lock stands); regionValueRefused is true when the region's value does not reach it, because its state or its default is "
                + "stricter. An agency's own value is never shown.");

        settings.MapPut("/{key}", SetAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set the region's value of a setting, and whether it is locked")
            .WithDescription("Both are required: locked is never assumed. An unlocked value is what an agency has until it sets its own; a locked "
                + "one stops agencies' own values (or, for a limit, looser ones) from being used without removing them, and so does it with the shortcuts "
                + "people chose for themselves, which come back when it is lifted. No agency's or person's value changes. "
                + "A value the setting's rules refuse, or a shortcut the region already uses for another action, is a 400 under errors.Value; a setting that is not a region's is a "
                + "400 under errors.Key. Setting an unlocked value equal to the product's default leaves the region with none. Audited, for every agency of the region to see, "
                + "with how many agencies' own values it stopped or resumed.");

        settings.MapDelete("/{key}", ResetAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take the region's value of a setting away, and its lock with it")
            .WithDescription("Each agency then has its own value again, or its state's or the product's default. Does nothing where the region has none. "
                + "A shortcut whose default keys the region uses for another action is a 400 under errors.Value; a setting that is not a region's is a 400 under errors.Key. Audited.");

        settings.MapPost("/{key}/preview", PreviewAsync)
            .WithSummary("Which agencies setting, locking or resetting the region's value would affect, without changing anything")
            .WithDescription("Send the value and locked as PUT takes them, or neither to preview a reset. Each list holds agency names: ownValueStops, whose own value would "
                + "no longer be used; ownValueResumes, whose own would be used again; regionValueRefused, which the region's value would not reach; "
                + "keysAlreadyUsed, for a shortcut, where another action already has those keys. Show it before a lock is placed or lifted.");

        MapPicklists(api.MapGroup("/region/picklists").WithTags("Region"));
        return settings;
    }

    /// <summary>The picklists the region publishes to its agencies (roadmap 3.11, D31), under the same permission.</summary>
    private static void MapPicklists(RouteGroupBuilder lists)
    {
        lists.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetRegionPicklistsQuery(), ct))
            .Produces<IReadOnlyList<RegionPicklistSummaryDto>>()
            .WithSummary("Every picklist the region may publish, and which it does")
            .WithDescription("Every list but the official code tables (NCIC and NIBRS), in group order, then by name. itemCount counts the published items that are "
                + "switched on. agenciesWithout counts the active agencies whose own list does not have what the region published: publish it again to finish them.");

        lists.MapGet("/{type}", async (string type, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetRegionPicklistQuery(type), ct) is { } list ? TypedResults.Ok(list) : ApiProblems.NotFound("picklist", "region's lists"))
            .Produces<RegionPicklistDto>()
            .WithSummary("One picklist as the region publishes it, with what each agency has of it")
            .WithDescription("A list the region never published comes with edition 0 and the default items its agencies started with; one it stopped publishing with its last "
                + "items. An item with published true may be switched off but not left out of the next publish; one with cannotBeSwitchedOff may only be relabelled. "
                + "agencies says, by the region's own labels, what publishing the list as it stands would still do to each (hasList is true when nothing is left) and what each keeps of its own. "
                + "What an agency's own labels and items are is never shown, only how many.");

        lists.MapPut("/{type}", (string type, PublishRegionPicklistRequest body, ISender sender, CancellationToken ct) => sender.Send(body.ToCommand(type), ct))
            .Produces<RegionPicklistPublishedDto>()
            .WithSummary("Publish a picklist: keep it as the region's, and copy it into each agency's own list")
            .WithDescription("Send the whole list in order (at most 500 items, at least one switched on), whether it is locked, and the edition it was read at. "
                + "In each active agency, items it lacks are added, matched by code in any letter case; a label or place it has not changed follows the region's; its own changes and items stay. "
                + "An item switched off here is switched off in an agency only where the list is locked. A locked list is the same in every agency: their own labels are put aside and their own "
                + "items switched off, coming back when the lock is lifted, and an agency's changes to it are refused. Nothing is deleted. Each agency is saved on its own: notCopiedTo names those that "
                + "could not be, and the same request, with the new edition, finishes them. An edition that has moved on is a 409; an item left out that was published, or a fixed item "
                + "switched off, is a 422. Audited: once for the region, for every agency to see, and each changed item in its agency's trail.");

        lists.MapDelete("/{type}", (string type, int? edition, ISender sender, CancellationToken ct) => sender.Send(new WithdrawRegionPicklistCommand(type, edition), ct))
            .Produces<RegionPicklistPublishedDto>()
            .WithSummary("Stop publishing a picklist, and lift its lock")
            .WithDescription("Each agency keeps its items and gets back what a lock had put aside, and a new agency starts from the product's defaults again. The region's list is kept for "
                + "publishing it again. edition is the one it was read at. Audited.");

        lists.MapPost("/{type}/preview", (string type, PreviewRegionPicklistRequest body, ISender sender, CancellationToken ct) => sender.Send(body.ToQuery(type), ct))
            .Produces<IReadOnlyList<RegionPicklistAgencyDto>>()
            .WithSummary("What publishing a picklist, locked or not, would do to each agency's list, without changing anything")
            .WithDescription("Send items and locked as PUT takes them, or no items to preview withdrawing the list. Items are named by the region's labels: added, changed, switchedOff, keepsOwnLabel, "
                + "stillOffered (switched off by the region, still on in the agency), keptOff (switched off by the agency itself), notForItsState (for agencies of another state), ownStops (the "
                + "agency's own label, or its switching the item off, put aside by the lock). ownItems counts the agency's items the region's list does not have that it goes on offering, ownItemsStop those a lock switches off, and ownResumes the items that lifting one gives back.");
    }

    private static async Task<IResult> SetAsync(string key, SetRegionSettingRequest body, ISender sender, CancellationToken ct)
    {
        await sender.Send(body.ToCommand(key), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ResetAsync(string key, ISender sender, CancellationToken ct)
    {
        await sender.Send(new ResetRegionSettingCommand(key), ct);
        return Results.NoContent();
    }

    private static Task<RegionSettingEffectDto> PreviewAsync(
        string key, PreviewRegionSettingRequest body, ISender sender, CancellationToken ct) =>
        sender.Send(body.ToQuery(key), ct);
}

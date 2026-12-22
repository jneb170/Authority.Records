using MediatR;
using Modules.Records.Application.Configurations.Region;

namespace Modules.Records.UI.Api;

/// <summary>
/// The region's own settings (roadmap 3.11, D7, D8 and D15): the values every agency of the jurisdiction starts from, and
/// which of them are locked. Held by a jurisdiction admin (<c>jurisdiction.settings</c>), as setting up an agency is; an
/// agency's own Admin does not hold it. The jurisdiction is the caller's: nothing in a request can choose another. It shows
/// the names of the region's agencies and which value each uses, and nothing of their records.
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

        return settings;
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

using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Pins;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// The signed-in user's own work, for the React home page (roadmap 2.2). Whose work it is comes from the session only:
/// the route takes no user, agency or limit.
/// </summary>
public static class MyWorkApiEndpoints
{
    public static RouteGroupBuilder MapMyWorkApi(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me").WithTags("My work");

        me.MapGet("/recent-work", (ISender sender, CancellationToken ct) => sender.Send(new GetMyRecentWorkQuery(), ct))
            .Produces<MyRecentWorkDto>()
            .WithSummary("Your drafts, the reports returned to you, and the records you last created or changed")
            .WithDescription($"Needs records.read. drafts: reports returned to you (newest return first), then the incidents, arrests and citations "
                + $"you started that are still drafts (an unissued citation is one), at most {GetMyRecentWorkQuery.RowsPerSection}; draftCount says how "
                + $"many there are in all. recent: the other records you created or changed (incidents, arrests, citations, names), one a colleague "
                + $"changed after you included, at most {GetMyRecentWorkQuery.RowsPerSection}. Only your own work: never a colleague's records, and no "
                + "row names a colleague or says what they did. "
                + "A record type you cannot read, and a restricted record you may not see, is left out as on the lists. "
                + "activityAtUtc is when you last did what activity says.");

        me.MapGet("/locks", (ISender sender, CancellationToken ct) => sender.Send(new GetMyLocksQuery(), ct))
            .Produces<MyLocksDto>()
            .WithSummary("The record locks you hold now")
            .WithDescription("Needs records.read. The incidents, arrests, citations, names, locations, narratives, property, vehicles, protection orders, warrants and field contacts you hold a lock on that has not lapsed, the oldest lock first, "
                + "each with when you took or last renewed it (lockedAtUtc; working on the record renews it) and when it lapses unless you keep working (expiresAtUtc). Only your own locks in your "
                + "agency: never a colleague's. A record type you cannot read, and a restricted record you may not see, is left out as on the lists. "
                + "To let one go, call the record's own DELETE /{area}/{id}/lock, which checks you hold it.");

        // Pinned records (roadmap 5.5): the user's own bookmarks. Whose pins comes from the session only. A pin of a record the
        // user may not see is refused as opening it is (404), and a pinned record they can no longer see is left out of the list
        // with no word about why.
        me.MapGet("/pins", (ISender sender, CancellationToken ct) => sender.Send(new GetMyPinsQuery(), ct))
            .Produces<MyPinsDto>()
            .WithSummary("Your pinned records")
            .WithDescription($"Needs records.read. The records you pinned in this agency (at most {PinnedRecord.MaxPerUser}), newest pin first, each "
                + "with its number and status. Only the ones you may see now: a record that was deleted, restricted or put out of your reach "
                + "is left out, and nothing says why. recordType is one of " + string.Join(", ", PinnedRecordTypes.All) + ".");

        me.MapGet("/pins/{recordType}/{recordId:guid}",
                (string recordType, Guid recordId, ISender sender, CancellationToken ct) =>
                    sender.Send(new IsRecordPinnedQuery(recordType, recordId), ct))
            .Produces<RecordPinStatusDto>()
            .WithSummary("Whether you pinned a record")
            .WithDescription("Needs records.read. pinned is false for a record you have not pinned. 404 for a record you may not see (or that is not there), as opening it.");

        me.MapPut("/pins/{recordType}/{recordId:guid}", async (string recordType, Guid recordId, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new PinRecordCommand(recordType, recordId), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Pin a record")
            .WithDescription($"Needs records.read. 404 for a record you may not see (or that is not there), as opening it. Pinning a pinned record "
                + $"changes nothing. 422 past {PinnedRecord.MaxPerUser} pins.");

        me.MapDelete("/pins/{recordType}/{recordId:guid}", async (string recordType, Guid recordId, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new UnpinRecordCommand(recordType, recordId), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Unpin a record")
            .WithDescription("Needs records.read. 204 whether or not the record was pinned.");

        // The user's own keyboard shortcuts (roadmap 5.3). Whose comes from the session only; a user changes only their own.
        me.MapGet("/hotkeys", (ISender sender, CancellationToken ct) => sender.Send(new GetMyHotkeysQuery(), ct))
            .Produces<MyHotkeysDto>()
            .WithSummary("Your keyboard shortcuts")
            .WithDescription("Needs config.read, which every role holds. agency: the agency's shortcuts, which a reset goes back to. overrides: "
                + "the ones you set for yourself, null for an action you have not changed. effective: what applies to you, and what "
                + "/agency/settings reports as hotkeys. canSave is false for the shared demo account, which keeps none of its own.");

        me.MapPut("/hotkeys", (SetMyHotkeysRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new SetMyHotkeysCommand(body.New, body.Modify, body.Save, body.Release), ct))
            .Produces<MyHotkeysDto>()
            .WithSummary("Set your keyboard shortcuts")
            .WithDescription("Needs config.read. Sets all four at once: a value is your own shortcut for that action, null or empty goes back "
                + "to the agency's. Shortcuts are keys like Alt+N, Ctrl+Shift+S, F2 or Escape; a letter or digit needs Alt or Ctrl. 400 "
                + "(validation, on the field) for something that is not a shortcut, one the browser keeps for itself, or one two of your "
                + $"shortcuts would share. 422 {SharedDemoAccount.OwnSettingsCode} for the shared demo account, which keeps none. Returns what GET returns.");

        // What the user chose for themselves on every device (roadmap 3.11, D25 to D29). Whose comes from the session only. Any
        // signed-in user, one who works in no agency included.
        me.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetMySettingsQuery(), ct))
            .Produces<MySettingsDto>()
            .WithSummary("Your own settings")
            .WithDescription("Any signed-in user. settings lists each setting a person may hold, with value, the one in use, and source, the layer it "
                + "came from: User when it is yours, else Agency, Region, State or Default. lockedBy names the layer whose lock keeps you from choosing, null when none does. Theme (system, light or dark) and Density "
                + "(auto, standard, comfortable or compact) are your defaults for a device where nothing was chosen: a choice kept on the device "
                + "comes first there, and the server does not know it. canSave is false for the shared demo account, which keeps none.");

        me.MapPut("/settings", (SetMySettingsRequest body, ISender sender, CancellationToken ct) => sender.Send(body.ToCommand(), ct))
            .Produces<MySettingsDto>()
            .WithSummary("Change your own settings")
            .WithDescription("Any signed-in user. Changes the settings it names and leaves your others as they are. A null or empty value takes yours "
                + "away, and so does the value you would have without one. 400 (validation) for a key that is not a setting of a "
                + "person's own, on settings[n].key, or a value the setting does not have, on settings[n].value; your shortcuts are changed with PUT /me/hotkeys. 422 "
                + $"{SharedDemoAccount.OwnSettingsCode} for the shared demo account. 409 concurrency when another device of yours changed the same setting at that moment. "
                + "Audited with the old and new value. Returns what GET returns.");

        return me;
    }
}

/// <summary>The settings to change, by key; those left out stay as they are.</summary>
public sealed record SetMySettingsRequest(IReadOnlyList<MySettingChange> Settings)
{
    public SetMySettingsCommand ToCommand() => new(Settings);
}

/// <summary>The shortcut the user wants for each action; null or empty goes back to the agency's.</summary>
public sealed record SetMyHotkeysRequest(string? New, string? Modify, string? Save, string? Release);

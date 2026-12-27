using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.OwnToDos;
using Modules.Records.Application.Pins;
using Modules.Records.Application.RecentRecords;
using Modules.Records.Application.WorkNotices;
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

        // Recently opened records (roadmap 5.1): the user's own list, kept as a type, an id and when. Whose list comes from the
        // session only, and the same two rules as the pins hold: a record they may not see is refused as opening it is (404), and
        // one they can no longer see is left out with no word about why.
        me.MapGet("/recent", (int? take, bool? pinned, ISender sender, CancellationToken ct) =>
                sender.Send(new GetMyRecentRecordsQuery(take, pinned ?? false), ct))
            .Produces<MyRecentRecordsDto>()
            .WithSummary("The records you opened or used lately")
            .WithDescription("Needs records.read. The records whose page you opened, or that you put into a form, in this agency, the latest first; take "
                + $"asks for the first so many. At most {RecentRecord.MaxPerType} of each type, for the agency's number of days (keptDays). Only the ones you "
                + "may see now: a record that was deleted, restricted or put out of your reach is left out, and nothing says why. A name merged into "
                + "another is listed as the one that was kept. detail tells a record from others of its kind (a date of birth, an address, a plate). "
                + "pinned=true gives your pinned records as pinnedItems too, newest pin first, opened lately or not (lastAtUtc is null where not). "
                + "Nobody else can read your list. recordType is one of " + string.Join(", ", PinnedRecordTypes.All) + ".");

        me.MapPut("/recent/{recordType}/{recordId:guid}",
                async (string recordType, Guid recordId, NoteRecentRecordRequest body, ISender sender, CancellationToken ct) =>
                {
                    await sender.Send(new NoteRecentRecordCommand(recordType, recordId, body.Act), ct);
                    return TypedResults.NoContent();
                })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Put a record at the top of your recent list")
            .WithDescription("Needs records.read. act is Opened when you opened the record's page, Used when you put it into a form. 404 for a record "
                + $"you may not see (or that is not there), as opening it. The oldest of its type goes when there are more than {RecentRecord.MaxPerType}.");

        me.MapDelete("/recent/{recordType}/{recordId:guid}", async (string recordType, Guid recordId, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new RemoveRecentRecordCommand(recordType, recordId), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a record off your recent list")
            .WithDescription("Needs records.read. 204 whether or not the record was on it. It comes back when you open it again.");

        me.MapDelete("/recent", async (ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ClearMyRecentRecordsCommand(), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Empty your recent list")
            .WithDescription("Needs records.read. In this agency only. Your pins stay, and so does the audit log.");

        // What happened to the user's work, on their home page (roadmap 4.4): ids and codes, written by the records' own events. Whose
        // they are comes from the session only; one about a record they may not see is left out with no word about why.
        me.MapGet("/notices", (int? take, ISender sender, CancellationToken ct) => sender.Send(new GetMyNoticesQuery(take), ct))
            .Produces<MyNoticesDto>()
            .WithSummary("Your notifications")
            .WithDescription("Needs records.read. What others did to your work in this agency, the latest first: a report returned or approved, one you "
                + "returned that is back for review, an answer to a request of yours, a case or a task given to you, a task you gave that is done. take asks "
                + $"for the first so many of totalCount. At most {WorkNotice.MaxPerUser}, for the agency's number of days (keptDays). Only about records you may see "
                + "now, and nothing says what was left out. Nobody else can read them. kind is one of " + string.Join(", ", WorkNoticeKinds.All)
                + "; recordType one of " + string.Join(", ", WorkNoticeRecordTypes.All) + ".");

        me.MapDelete("/notices/{id:guid}", async (Guid id, DateTime upTo, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ClearMyNoticesCommand(upTo.ToUniversalTime(), id), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Clear a notification")
            .WithDescription("Needs records.read. upTo is its happenedAtUtc: one that says something newer by now stays. 204 whether or not it was there.");

        me.MapDelete("/notices", async (DateTime upTo, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ClearMyNoticesCommand(upTo.ToUniversalTime()), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Clear your notifications")
            .WithDescription("Needs records.read. In this agency only. upTo is the happenedAtUtc of the newest one you have seen: later ones stay.");

        // The user's own to-dos (roadmap 4.4): text they typed for themselves, which no request gives to anyone else.
        me.MapGet("/to-dos", (ISender sender, CancellationToken ct) => sender.Send(new GetMyToDosQuery(), ct))
            .Produces<MyToDosDto>()
            .WithSummary("Your to-dos")
            .WithDescription("Needs records.read. The open ones in this agency, the latest first. Nobody else can read them, and they are part of no record. "
                + "An open one is deleted after keptDays days. offered is false where the agency keeps no such lists, and on a demo account that several "
                + "visitors share.");

        me.MapPost("/to-dos", (AddToDoRequest body, ISender sender, CancellationToken ct) => sender.Send(new AddToDoCommand(body.Text), ct))
            .Produces<ToDoDto>()
            .WithSummary("Add a to-do")
            .WithDescription($"Needs records.read. At most {OwnToDo.TextMaxLength} characters, and {OwnToDo.MaxOpen} open ones; 422 beyond that, or where offered is false.");

        me.MapPut("/to-dos/{id:guid}", async (Guid id, TickToDoRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new TickToDoCommand(id, body.Done), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Tick a to-do off, or take the tick back")
            .WithDescription("Needs records.read. One ticked off leaves the list and is deleted within about a day; until then done=false brings it back.");

        // What the user chose for themselves on every device (roadmap 3.11, D25 to D29). Whose comes from the session only. Any
        // signed-in user, one who works in no agency included.
        me.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetMySettingsQuery(), ct))
            .Produces<MySettingsDto>()
            .WithSummary("Your own settings")
            .WithDescription("Any signed-in user. settings lists each setting a person may hold, with value, the one in use, and source, the layer it "
                + "came from: User when it is yours, else Role (the highest-ranked role you hold in the agency you are in), Agency, Region, State or Default. "
                + "lockedBy names the layer whose lock keeps you from choosing, null when none does. "
                + "ownValue is what you chose, in use or not, null when you chose nothing; inheritedValue and inheritedSource are what you have without it. "
                + "HotkeyNew, HotkeyModify, HotkeySave and HotkeyRelease are your keyboard shortcuts, the same in every agency you work in: where yours has the keys "
                + "of another action in the agency you are in, it is not used there and keysTakenBy names that action's setting. Theme (system, light or dark) and Density "
                + "(auto, standard, comfortable or compact) are your defaults for a device where nothing was chosen: a choice kept on the device "
                + "comes first there, and the server does not know it. StartingScreen (Home, FirstList or Search) is where you start after signing in or changing agency; "
                + "one you can't open is passed over, whoever chose it. canSave is false for the shared demo account, which keeps none.");

        me.MapPut("/settings", (SetMySettingsRequest body, ISender sender, CancellationToken ct) => sender.Send(body.ToCommand(), ct))
            .Produces<MySettingsDto>()
            .WithSummary("Change your own settings")
            .WithDescription("Any signed-in user. Changes the settings it names and leaves your others as they are. A null or empty value takes yours "
                + "away, and so does the theme or density you would have without one; a shortcut you name is kept as yours in every agency, whatever this one gives. 400 (validation) for a key that is not a setting of a "
                + "person's own, on settings[n].key, or, on settings[n].value, a value the setting does not have, one your region, your agency or "
                + "your role has locked, a starting screen you can't open, "
                + "or a shortcut whose keys another of your actions has. 422 "
                + $"{SharedDemoAccount.OwnSettingsCode} for the shared demo account. 409 concurrency when another device of yours changed the same setting at that moment. "
                + "Audited with the old and new value. Returns what GET returns.");

        return me;
    }

    /// <summary>What was done with a record is a word on the wire, not a number.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options) =>
        options.Converters.Add(new JsonStringEnumConverter<RecentRecordAct>(namingPolicy: null, allowIntegerValues: false));
}

/// <summary>What you did with the record: opened its page, or put it into a form.</summary>
public sealed record NoteRecentRecordRequest([property: JsonRequired] RecentRecordAct Act);

/// <summary>What to do, in your own words.</summary>
public sealed record AddToDoRequest([property: JsonRequired] string Text);

/// <summary>Whether it is done.</summary>
public sealed record TickToDoRequest([property: JsonRequired] bool Done);

/// <summary>The settings to change, by key; those left out stay as they are.</summary>
public sealed record SetMySettingsRequest(IReadOnlyList<MySettingChange> Settings)
{
    public SetMySettingsCommand ToCommand() => new(Settings);
}

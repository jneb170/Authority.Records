using MediatR;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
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
                + "/agency/settings reports as hotkeys.");

        me.MapPut("/hotkeys", (SetMyHotkeysRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new SetMyHotkeysCommand(body.New, body.Modify, body.Save, body.Release), ct))
            .Produces<MyHotkeysDto>()
            .WithSummary("Set your keyboard shortcuts")
            .WithDescription("Needs config.read. Sets all four at once: a value is your own shortcut for that action, null or empty goes back "
                + "to the agency's. Shortcuts are keys like Alt+N, Ctrl+Shift+S, F2 or Escape; a letter or digit needs Alt or Ctrl. 400 "
                + "(validation, on the field) for something that is not a shortcut, one the browser keeps for itself, or one two of your "
                + "shortcuts would share. Returns what GET returns.");

        return me;
    }
}

/// <summary>The shortcut the user wants for each action; null or empty goes back to the agency's.</summary>
public sealed record SetMyHotkeysRequest(string? New, string? Modify, string? Save, string? Release);

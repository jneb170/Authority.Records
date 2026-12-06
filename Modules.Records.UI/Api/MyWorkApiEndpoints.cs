using MediatR;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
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

        return me;
    }
}

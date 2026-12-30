using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// The message monitor (roadmap 1G.0 PR 9): what waits or needs a person, by cause, the messages, one with its tries, what it
/// carried, "process again", a connection's messages by day, and the alert the menu shows. The permissions are the requests':
/// <c>interface.read</c>, <c>interface.replay</c> for "process again" and <c>interface.content</c> for what a message carried.
/// </summary>
public static class InterfaceMessageApiEndpoints
{
    public static void MapInterfaceMessageApi(this RouteGroupBuilder interfaces, RouteGroupBuilder connections)
    {
        interfaces.MapGet("/alert", (ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceAlertQuery(), ct))
            .Produces<InterfaceAlertDto>()
            .WithSummary("The live connections with a problem")
            .WithDescription("Needs interface.read. One entry per live connection with messages held or failed, or not processed, for longer than "
                + "the agency's minutes before an alert; held and failed ones only for its days in the alert. sendProblem while its other system has not been "
                + "answering, or has refused us, for that long, notSent for records that could not be sent and sendLate for those that should have been. "
                + "acceptanceStopped, from the moment it stops, while the connection's automatic acceptance is stopped, with why in acceptanceStopReason. "
                + "For the menu's count and the banner. Names no record.");

        connections.MapGet("/{id:guid}/traffic", (Guid id, DateOnly from, DateOnly to, bool? byHour, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceTrafficQuery(id, from, to, byHour ?? false), ct))
            .Produces<InterfaceTrafficDto>()
            .WithSummary("A connection's messages by day and type")
            .WithDescription("Needs interface.read. For up to 31 days of the agency's calendar, or with byHour=true for one day by the hour: how "
                + "many messages came, by type, and how many were used, held nothing new, are held, failed or wait. Of test messages while the "
                + "connection is in set-up or test (testMode). Days and hours with none are left out.");

        var messages = interfaces.MapGroup("/messages");

        messages.MapGet("/groups", (Guid? connectionId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceMessageGroupsQuery(connectionId), ct))
            .Produces<IReadOnlyList<InterfaceMessageGroupDto>>()
            .WithSummary("What waits or needs a person, by connection and cause")
            .WithDescription("Needs interface.read. One entry per cause on a connection, however many messages it holds up: failed ones first, then "
                + "held ones, then those that wait. reasonKey names the reason in the other message routes; canProcessAgain says how many "
                + "can go back now, and whyNot why none can. A retired connection's only when it is asked for by connectionId.");

        messages.MapGet("/", (
                Guid? connectionId, InterfaceMessageView? view, InterfaceMessageOutcome? outcome, InterfaceHeldCause? heldCause, string? reasonKey,
                DateOnly? day, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceMessagesPageQuery(connectionId, view ?? InterfaceMessageView.NeedsPerson, outcome, heldCause, reasonKey, day,
                    page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct))
            .Produces<InterfaceMessagePageDto>()
            .ProducesValidationProblem()
            .WithSummary("Messages other systems sent, newest first")
            .WithDescription("Needs interface.read. view is NeedsPerson (the default: held or failed), Waiting, Done or All; outcome, heldCause and "
                + "reasonKey narrow it to one of GET /interfaces/messages/groups, day to one day of the agency's calendar. It looks back the days "
                + "the agency keeps what a message carries, or test ones are kept (days). callId and callNumber only while the caller may see that call; "
                + "recordWithheld says it names one they may not.");

        messages.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInterfaceMessageQuery(id), ct) is { } message ? TypedResults.Ok(message) : ApiProblems.NotFound("message"))
            .Produces<InterfaceMessageDto>()
            .WithSummary("One message, with its tries")
            .WithDescription("Needs interface.read. How it came, what became of it and why, and each try with the mapping version it used. "
                + "Nothing it carried. processAgainRefusal and contentRefusal say why the caller cannot do either, and are null when they can.");

        messages.MapGet("/{id:guid}/content", async (Guid id, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.Send(new GetInterfaceMessageContentQuery(id), ct)))
            .Produces<InterfaceMessageContentDto>()
            .WithSummary("What a message carried")
            .WithDescription("Needs interface.content and the caller's own access to what it is about: for a call for service call.remarks and "
                + "restricted.juvenile, and to see every call it names (403 otherwise). Each opening is recorded in the audit log. 422 when it is no "
                + "longer kept (interface.message.content-gone) or cannot be read (interface.message.unreadable, interface.message.unopened).");

        messages.MapPost("/{id:guid}/process-again", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ProcessInterfaceMessageAgainCommand(id), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Process one held or failed message again")
            .WithDescription("Needs interface.replay. It goes back to waiting, with the agency's full number of tries, and the engine takes it with the "
                + "mapping and the code answers that are live then. Refused for any other message (interface.message.not-held), one whose "
                + "content is no longer kept (interface.message.content-gone) and a connection that is not receiving (interface.message.connection).");

        messages.MapPost("/process-again", (ProcessMessageGroupAgainRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new ProcessInterfaceMessageGroupAgainCommand(body.ConnectionId, body.Outcome, body.HeldCause, body.ReasonKey ?? ""), ct))
            .Produces<InterfaceProcessAgainDto>()
            .ProducesValidationProblem()
            .WithSummary("Process every message of one cause again")
            .WithDescription("Needs interface.replay. The group is one of GET /interfaces/messages/groups, by its connectionId, outcome, heldCause and "
                + "reasonKey. Those never sent back go first, then the oldest, 5,000 at most: left says how many are still to send. Those whose content is no longer kept stay "
                + "as they are. acceptanceBatchId is the batch they are accepted with, whose count is confirmed when it is large; null where the "
                + "connection accepts nothing. Refused for a connection that is not receiving (interface.message.connection).");

        messages.MapPost("/batches/{batchId:guid}/confirm", async (Guid batchId, ConfirmBatchCountRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceReplayCountCommand(batchId, body.Reports, body.Corrections), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Confirm the count of messages that were processed again")
            .WithDescription("Needs interface.replay. " + InterfaceAcceptanceApiEndpoints.ConfirmRules);
    }

    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceMessageView>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceAttemptResult>());
    }

    /// <summary>The body of <c>POST /interfaces/messages/process-again</c>: one of the monitor's groups.</summary>
    public sealed record ProcessMessageGroupAgainRequest(
        [property: JsonRequired] Guid ConnectionId,
        [property: JsonRequired] InterfaceMessageOutcome Outcome,
        InterfaceHeldCause? HeldCause,
        string? ReasonKey);
}

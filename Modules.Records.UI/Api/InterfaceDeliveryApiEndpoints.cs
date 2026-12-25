using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// The sending half of the monitor (roadmap 1G.0 PR 12b): how each connection's other system answers, what waits and failed, "send again", and what a message said.
/// The permissions are the requests': <c>interface.read</c>, <c>interface.replay</c> for "send again" and <c>interface.content</c> for what was sent.
/// </summary>
public static class InterfaceDeliveryApiEndpoints
{
    public static void MapInterfaceDeliveryApi(this RouteGroupBuilder interfaces, RouteGroupBuilder connections)
    {
        interfaces.MapGet("/deliveries", (Guid? connectionId, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceDeliveriesQuery(connectionId), ct))
            .Produces<InterfaceDeliveriesDto>()
            .WithSummary("How sending stands on each connection")
            .WithDescription("Needs interface.read. Every connection that sends records by a rule, a retired one never: problem while its other system is not answering "
                + "or refuses us (its records wait, and one goes out at nextTryUtc), for the agency's days in the alert after the last try, how many records wait, how many are late though nothing holds them up, and how "
                + "many could not be sent, by cause. Counts only. waiting, and a problem's failuresInRow and nextTryUtc, are null when the caller is not told: courtOrdersLeftOut says that they do not both carry court orders out and read the "
                + "register, and that the monitor does not tell them everything of records that an order may hold. mayListRecords says whether they may ask for the records themselves, and with interface.replay send a record or a period again. "
                + "sendAgainRefusal says why nothing can be sent again on a connection now, and is null when it can. allHeldUpSinceUtc says since when nothing is sent to any system, "
                + "because the check of the records after a restore has not ended well; null when it does not hold sending up.");

        interfaces.MapGet("/state-reports", (ISender sender, CancellationToken ct) => sender.Send(new GetStateReportsQuery(), ct))
            .Produces<StateReportsDto>()
            .WithSummary("How the monthly reports to the state stand")
            .WithDescription("Needs interface.read. The agency's NIBRS submissions, which a person sends and no connection does, read from their own store and naming no record. unfinished: "
                + $"those being prepared, that could not be, that have nothing in them to send, that wait to be sent, and that the state has not answered all of; what waits for the state after the others, each the newest first, at most {GetStateReportsHandler.MostListed} "
                + "(moreUnfinished counts the rest). lastSent: the one sent last, by the day recorded. pastDueMonths: the months (YYYY-MM) whose due day has passed with none recorded as sent. "
                + "reports and problem are null unless the caller holds nibrs.report, who may open the submissions themselves at /nibrs/submissions.");

        connections.MapGet("/{id:guid}/deliveries/records", (
                Guid id, InterfaceDeliveryView? view, InterfaceFailureCause? cause, string? reasonKey, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceDeliveryRecordsPageQuery(id, view ?? InterfaceDeliveryView.Failed, cause, reasonKey, page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct))
            .Produces<InterfaceDeliveryRecordPageDto>()
            .ProducesValidationProblem()
            .WithSummary("The records of a connection that could not be sent, or wait")
            .WithDescription("Needs interface.read, and to both carry court orders out (court-order.carry-out) and read the register of them: 403 otherwise, whatever there is. view is Failed "
                + "(the default) or Waiting; cause and reasonKey narrow the failed ones to one of GET /interfaces/deliveries. The longest first, and only records the caller may see.");

        connections.MapPost("/{id:guid}/send-again/record", async (Guid id, SendRecordAgainRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new SendInterfaceRecordAgainCommand(id, body.RecordType ?? "", body.RecordId), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .WithSummary("Send one record again")
            .WithDescription("Needs interface.replay, to both carry court orders out (court-order.carry-out) and read the register of them (403 otherwise, whatever there is), and to see the record (recordType: Arrest). It is looked at again as it is now, though the other system refused it or has "
                + "it already: a live rule must be for it, and what may not leave is held back as ever. The answer is the same whatever becomes of it. "
                + "422 interface.send-again.connection when the connection is not live or no live rule sends records on it.");

        connections.MapPost("/{id:guid}/send-again/failed", (Guid id, SendFailuresAgainRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new SendInterfaceFailuresAgainCommand(id, body.Cause, body.ReasonKey ?? ""), ct))
            .Produces<InterfaceSendAgainDto>()
            .ProducesValidationProblem()
            .WithSummary("Send every record of one failure again")
            .WithDescription("Needs interface.replay. cause and reasonKey are one of the failures of GET /interfaces/deliveries. The longest failed go first, 5,000 at most: left says "
                + "how many are still to send. Records that change now go before them. 422 interface.send-again.connection as for one record.");

        connections.MapPost("/{id:guid}/send-again/period", (Guid id, SendPeriodAgainRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new SendInterfacePeriodAgainCommand(id, body.From, body.To, body.AlsoWhatTheyHave ?? false), ct))
            .Produces<InterfaceSendAgainDto>()
            .ProducesValidationProblem()
            .WithSummary("Look at every record of some days again")
            .WithDescription("Needs interface.replay, and the two court order permissions as for one record. Up to 31 days of the agency's calendar, by when the arrest was made. Records that never went (they changed before the rule was "
                + "live, or were held back for something that is gone) are sent; with alsoWhatTheyHave=true those that the other system has already go again too. records counts those "
                + "looked at, without any that a court sealed or that is held for an order, whoever asks. 422 interface.send-again.connection as for one record.");

        interfaces.MapGet("/ledger/{entryId:guid}/content", async (Guid entryId, string recordType, Guid recordId, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInterfaceSentContentQuery(entryId, recordType, recordId), ct) is { } content
                    ? TypedResults.Ok(content)
                    : ApiProblems.NotFound("ledger line"))
            .Produces<InterfaceSentContentDto>()
            .WithSummary("What a message to another system said")
            .WithDescription("Needs interface.content, and to see the record now. entryId, recordType and recordId are a line of GET /interfaces/ledger that names its record. "
                + "404 for a line or a record the caller may not see; 403 when the message names a person they may not see. Each opening is recorded in the audit log as a "
                + "view of the record. 422 for a record that was held back (interface.ledger.not-sent), and when what it said is no longer kept (interface.message.content-gone) or cannot be "
                + "read (interface.message.unreadable, interface.message.unopened).");
    }

    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceFailureCause>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceDeliveryView>());
        // Sent against due (PR 15b).
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSentDifference>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSendStanding>());
        // The monthly reports to the state (PR 16).
        options.Converters.Add(new JsonStringEnumConverter<InterfaceLedgerSource>());
        options.Converters.Add(new JsonStringEnumConverter<StateReportStep>());
    }

    /// <summary>The body of <c>POST /interfaces/connections/{id}/send-again/record</c>.</summary>
    public sealed record SendRecordAgainRequest(string? RecordType, [property: JsonRequired] Guid RecordId);

    /// <summary>The body of <c>POST /interfaces/connections/{id}/send-again/failed</c>: one of the monitor's failures.</summary>
    public sealed record SendFailuresAgainRequest([property: JsonRequired] InterfaceFailureCause Cause, string? ReasonKey);

    /// <summary>The body of <c>POST /interfaces/connections/{id}/send-again/period</c>.</summary>
    public sealed record SendPeriodAgainRequest([property: JsonRequired] DateOnly From, [property: JsonRequired] DateOnly To, bool? AlsoWhatTheyHave);
}

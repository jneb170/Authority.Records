using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Printing;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Api;

/// <summary>
/// What leaves through the interface engine (roadmap 1G.0 PR 12a): the dry run of a message over a past period, and the ledger of
/// what was sent and what was held back, with its print (PR 14b). The permissions are the requests': <c>interface.configure</c> for the dry run and
/// <c>interface.audit</c> for the ledger.
/// </summary>
public static class InterfaceReleaseApiEndpoints
{
    public static void MapInterfaceReleaseApi(this RouteGroupBuilder interfaces, RouteGroupBuilder connections)
    {
        connections.MapGet("/{id:guid}/would-send", (
                Guid id, string messageType, DateOnly from, DateOnly to, ArrestForBookingTrigger? trigger, Guid? facilityId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetWouldBeSentQuery(id, messageType, from, to, trigger ?? ArrestForBookingTrigger.Recorded, facilityId), ct))
            .Produces<WouldBeSentDto>()
            .ProducesValidationProblem()
            .WithSummary("What a connection would have been sent over some days")
            .WithDescription("Needs interface.configure. Sends nothing and writes nothing. For up to 31 days of the agency's calendar: how many records "
                + "the message (messageType: arrest-for-booking) would have carried, how many would have been held back and why, and how many it is "
                + "not for. trigger is Recorded (the default: an arrest with a charge, bound for the jail) or Approved (once approved as well); "
                + "facilityId narrows it to one booking facility. records lists at most 200, and only those the caller may see; notListed counts the "
                + "rest. courtOrdersLeftOut says that some or all court orders are not taken into account, because the caller does not both carry orders "
                + "out and read the register: what would really go may be less. An arrest that carries a court's mark is then in no count at all, "
                + "whether it would go or not. 422 interface.release.not-sent when the connection does not send that message.");

        connections.MapGet("/{id:guid}/sent-against-due", (Guid id, DateOnly from, DateOnly to, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceSentAgainstDueQuery(id, from, to), ct))
            .Produces<InterfaceSentAgainstDueDto>()
            .ProducesValidationProblem()
            .WithSummary("What a connection was sent, against what its live rule sends now")
            .WithDescription("Needs interface.audit, court-order.carry-out and court-order.read: a record that is not as the other system has it can be one a court order "
                + "holds back, and so can a count of them. Sends nothing and writes nothing. For up to 31 days of the agency's calendar: the arrests made on those days and "
                + "those sent on them. differences counts, and records lists (at most 200, only those the caller may see; notListed counts the rest), each that differs: "
                + "HeldBackNow (they have it, and it would be held back), OutOfDate (fields names what differs, never what it says; null when what was sent is not kept), NeverSent, "
                + "NoLongerSent, NameRecordDiffers (the person's name record says something else than the arrest that was sent). standing says whether it waits "
                + "to be sent, failed, or nothing is due. ruleNumber is null when no rule is live, and then nothing is compared. "
                + "closedLeftOut says that records which carry a court's mark that closes them to the caller are in no count, whether or not there are any.");

        interfaces.MapGet("/ledger", (
                Guid? connectionId, InterfaceLedgerOutcome? outcome, InterfaceWithheldReason? reason, DateOnly? from, DateOnly? to,
                int? page, int? pageSize, bool? sentBefore, InterfaceLedgerSource? source, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceLedgerPageQuery(connectionId, outcome, reason, from, to, page ?? 1, pageSize ?? ListPaging.DefaultPageSize,
                    sentBefore ?? false, source), ct))
            .Produces<InterfaceLedgerPageDto>()
            .ProducesValidationProblem()
            .WithSummary("What was sent to other systems and what was held back, newest first")
            .WithDescription("Needs interface.audit. One line per record sent or held back: to whom, when, which message and, for one held back, why; and one per monthly report to the "
                + "state (a NIBRS submission), which names no record. "
                + "Never what a record says. outcome is Sent once the other system said that it has it, NotConfirmed while it has not (it may), Refused or "
                + "Withheld; sentBefore=true keeps the records held back after something of them went. recordId and recordNumber only while the caller may see the record; recordNotShown says they may not, or "
                + "that it is sealed; recordVoided that it was voided and has no page. from and to are days of the agency's calendar. courtOrdersLeftOut says that some or all lines about court "
                + "orders are not among them, because the caller does not both carry orders out and read the register: for them "
                + "a record that is not on the list may be waiting, may have failed, may be one no rule sends, or may be held back. "
                + "tellsOfCourtOrders says that the caller reads the register, so a line can give a court order as its reason: both can be true, for who reads the register "
                + "and carries no order out. source=Connections or StateReports keeps the lines of one store. A line of a monthly report to the state has stateReport, and neither "
                + "connectionId nor a record: its id is the submission's, atUtc is when it was recorded as sent (or its file taken out, while nobody has recorded that), and from and to "
                + "find it by the day it was sent on. outcome is NotConfirmed until the state answers anything of it, then Sent, or Refused once it is withdrawn. stateReport.reports, how many "
                + "reports it holds, is null unless the caller holds nibrs.report.");

        interfaces.MapPost("/ledger/print", async (PrintLedgerRequest? body, ISender sender, CancellationToken ct) =>
            {
                var report = await sender.Send(new PrintInterfaceLedgerCommand(
                    body?.ConnectionId, body?.Outcome, body?.Reason, body?.From, body?.To, body?.SentBefore ?? false, body?.Recipient, body?.Source), ct);
                return TypedResults.File(new RecordReportPdfDocument(report).GeneratePdf(), Pdf, report.FileName);
            })
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .ProducesValidationProblem()
            .WithSummary("Print what was sent to other systems and what was held back")
            .WithDescription("Needs interface.audit. Every line of GET /interfaces/ledger for the same choices, as the caller is shown them, with the names of the fields that left and never what "
                + $"they said. recipient (up to {RecordOutputs.RecipientMaxLength} characters) is who the copy is for: printed and logged. The output log says that it was printed, not how many lines or which were asked for. "
                + $"422 interface.ledger.too-many above {PrintInterfaceLedgerHandler.MaxLines} lines, or the agency's ExportMaxRows if that is fewer.");
    }

    private const string Pdf = "application/pdf";

    /// <summary>The body of <c>POST /interfaces/ledger/print</c>: the choices of <c>GET /interfaces/ledger</c>.</summary>
    public sealed record PrintLedgerRequest(
        Guid? ConnectionId, InterfaceLedgerOutcome? Outcome, InterfaceWithheldReason? Reason, DateOnly? From, DateOnly? To, bool? SentBefore, string? Recipient, InterfaceLedgerSource? Source = null);
}

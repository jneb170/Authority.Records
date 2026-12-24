using MediatR;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// What leaves through the interface engine (roadmap 1G.0 PR 12a): the dry run of a message over a past period, and the ledger of
/// what was sent and what was held back. The permissions are the requests': <c>interface.configure</c> for the dry run and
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

        interfaces.MapGet("/ledger", (
                Guid? connectionId, InterfaceLedgerOutcome? outcome, InterfaceWithheldReason? reason, DateOnly? from, DateOnly? to,
                int? page, int? pageSize, bool? sentBefore, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceLedgerPageQuery(connectionId, outcome, reason, from, to, page ?? 1, pageSize ?? ListPaging.DefaultPageSize,
                    sentBefore ?? false), ct))
            .Produces<InterfaceLedgerPageDto>()
            .ProducesValidationProblem()
            .WithSummary("What was sent to other systems and what was held back, newest first")
            .WithDescription("Needs interface.audit. One line per record sent or held back: to whom, when, which message and, for one held back, why. "
                + "Never what a record says. outcome is Sent once the other system said that it has it, NotConfirmed while it has not (it may), Refused or "
                + "Withheld; sentBefore=true keeps the records held back after something of them went. recordId and recordNumber only while the caller may see the record; recordNotShown says they may not, or "
                + "that it is sealed. from and to are days of the agency's calendar. courtOrdersLeftOut says that some or all lines about court "
                + "orders are not among them, because the caller does not both carry orders out and read the register: for them "
                + "a record that is not on the list may be waiting, may have failed, may be one no rule sends, or may be held back.");
    }
}

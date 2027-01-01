using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The details of an order that the check after a restored backup wrote again from the carried-out journal (<see cref="WriteAgain"/>): the journal has its number, its
/// kind and its records, and everything else is on the court's paper alone. Somebody types it in, once (roadmap 1.20 PR 10e).
/// </summary>
public sealed partial class CourtOrder
{
    /// <summary>
    /// The register never had whom the order is about, nor the court, and the order is in force. Not one whose person it forgot (<see cref="IsPersonForgotten"/>,
    /// <see cref="IsReduced"/>): that looks the same, and typing the name back is what the court forbade. Nor one whose person is on none of its records any more
    /// (<see cref="HasNobodyLeft"/>), which forgets them once it is verified. Nor one that was lifted: nothing is done with it any more.
    /// </summary>
    public bool LacksDetails =>
        CarriedOutAtUtc is not null && MarksRecords && SubjectName.Length == 0 && Court is null && !IsPersonForgotten && !IsReduced && !HasNobodyLeft && !IsLifted;

    /// <summary>Refuses every other order. In the audit trail it reads as a name that was not taken does.</summary>
    public void EnsureLacksDetails()
    {
        if (!LacksDetails)
            throw new DomainException(CourtOrders.DetailsCode,
                "The details of this order cannot be entered here. That is for an order that was written again after a restored backup, and is done once.");
    }

    /// <summary>
    /// Enters what the paper says and how it arrived. A later order can have taken the person out of a record meanwhile with nothing on this one to say that it was them, since it
    /// named nobody then: the caller asks first who is on its records now (<paramref name="personOn"/>). Where that is nobody of this name the details are refused, last of all:
    /// what is wrong with a date is said whoever is named. A refusal leaves the order half entered, so the caller saves nothing.
    /// </summary>
    /// <param name="personOn">The lines on whose record the person is now. Of any other, somebody has to say whether they are, as where a later order left it in doubt.</param>
    /// <param name="today">Today on the agency's calendar.</param>
    /// <param name="carriedOutOn">The day the order was carried out, on the agency's calendar.</param>
    public void EnterDetails(
        CourtOrderDetails details, CourtOrderReceipt receipt, IReadOnlySet<Guid> personOn, int targetDays, DateOnly today, DateOnly carriedOutOn)
    {
        EnsureLacksDetails();
        if (receipt.ReceivedOn > carriedOutOn)
            throw new DomainException("court-order.date", "The order cannot be received after the day it was carried out.");
        if (_letters.Exists(l => l.SentOn < receipt.ReceivedOn))
            throw new DomainException("court-order.date", "A letter about this order is recorded as sent before that day. The order cannot be received after it.");
        ApplyDetails(Kind(), details, receipt.From, today);
        ApplyReceipt(Kind(), receipt, targetDays, today);
        if (!_scopeLines.Exists(l => personOn.Contains(l.Id) && !l.IsEndedAsRemoved && !l.IsPersonOut))
            throw new DomainException(CourtOrders.DetailsCode,
                "The details were not entered. Check the name and the date of birth against the paper and the person's own record.");
        foreach (var line in _scopeLines.Where(l => !personOn.Contains(l.Id)))
            LosePerson(line, isCertain: false);
        MarkContentChanged();
        AddDomainEvent(Changed("details entered after a restored backup"));
    }
}

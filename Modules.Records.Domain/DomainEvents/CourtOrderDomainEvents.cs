namespace Modules.Records.Domain.DomainEvents;

// Court orders (roadmap 1.20 and 3.3). Every event carries the order's id, its number and statuses (a carry-out: its
// effect and how many records it had) and nothing else: never the subject, the court, the cause number, the kind, a
// record in its scope or typed text (decision D25), and no date either: a date counted from the receipt by the kind's
// rule (61 days, 30 business days) says which kind it is. An expunction requires the agency to forget the person, and
// these events are copied into the outbox and the audit trail.

/// <summary>A court order, or a petition notice that came before one, was logged.</summary>
public sealed record CourtOrderLoggedDomainEvent(Guid OrderId, int Year, long Number, string Status) : DomainEvent;

/// <summary>An order's details, date, hold or scope changed. <paramref name="What"/> is one of a few fixed phrases.</summary>
public sealed record CourtOrderChangedDomainEvent(Guid OrderId, int Year, long Number, string What) : DomainEvent
{
    /// <summary>The order keeps, from now on, what a lifted order kept of a name: that order's lift did it, and nobody edited this one.</summary>
    public const string TookOver = "took over what a lifted order kept";
}

/// <summary>An order moved from one status to another.</summary>
public sealed record CourtOrderStatusChangedDomainEvent(Guid OrderId, int Year, long Number, string From, string To) : DomainEvent;

/// <summary>
/// An order was carried out (D31): every record in its scope was dealt with in one transaction. The only event a carry-out
/// raises: no record it removed or touched says so. <paramref name="Effect"/> is what the order did, never its kind.
/// </summary>
public sealed record CourtOrderCarriedOutDomainEvent(Guid OrderId, int Year, long Number, string Effect, int LineCount) : DomainEvent;

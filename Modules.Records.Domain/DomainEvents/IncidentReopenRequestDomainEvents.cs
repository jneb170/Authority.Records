namespace Modules.Records.Domain.DomainEvents;

// Reopen on request (roadmap 1.1 PR 8). The actor is UserId, which the audit factory reads first. The request's reason
// is in its event, as the reopen and void reasons are (it becomes the report's reopen reason); a decline's reason is
// not: it stays on the request row, shown only to the requester and to those who may reopen reports, as return
// comments are.

/// <summary>An author asked for a closed incident report to be reopened.</summary>
public sealed record IncidentReopenRequestedDomainEvent(
    Guid IncidentId,
    Guid RequestId,
    Guid UserId,
    string Reason)
    : DomainEvent;

/// <summary>
/// A pending reopen request ended with the report reopened: approved (<see cref="ReopenedDirectly"/> false), or reopened
/// in one step by someone else while it waited (true), whose own reason the report then carries.
/// </summary>
public sealed record IncidentReopenRequestApprovedDomainEvent(
    Guid IncidentId,
    Guid RequestId,
    Guid UserId,
    Guid RequestedByUserId,
    bool ReopenedDirectly)
    : DomainEvent;

/// <summary>A pending reopen request was declined, with a reason kept on the request.</summary>
public sealed record IncidentReopenRequestDeclinedDomainEvent(
    Guid IncidentId,
    Guid RequestId,
    Guid UserId,
    Guid RequestedByUserId)
    : DomainEvent;

/// <summary>
/// A pending reopen request was withdrawn by its requester, or ended because the report was voided (<see cref="OnVoid"/>)
/// or reopened by the requester themselves (<see cref="OnReopen"/>).
/// </summary>
public sealed record IncidentReopenRequestWithdrawnDomainEvent(
    Guid IncidentId,
    Guid RequestId,
    Guid UserId,
    Guid RequestedByUserId,
    bool OnVoid,
    bool OnReopen)
    : DomainEvent;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when a supervisor reopens a closed incident (issue #123). Carries the reason so the
/// audit trail shows why a finalised report was opened again.
/// </summary>
public sealed record IncidentReopenedDomainEvent(
    Guid IncidentId,
    Guid UserId,
    string Reason)
    : DomainEvent;

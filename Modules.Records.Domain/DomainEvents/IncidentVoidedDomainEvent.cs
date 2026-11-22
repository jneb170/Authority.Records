using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when an opened incident is voided. Carries the reason so the audit trail shows
/// why the record was voided, and the status it was voided from (issue #122).
/// </summary>
public sealed record IncidentVoidedDomainEvent(
    Guid IncidentId,
    Guid UserId,
    string Reason,
    RecordStatus PreviousStatus)
    : DomainEvent;

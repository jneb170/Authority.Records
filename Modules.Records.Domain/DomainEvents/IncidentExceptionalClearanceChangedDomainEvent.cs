namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An incident's exceptional clearance (NIBRS DE 4 and DE 5) was set, replaced or removed. The
/// audit trail records it with the values before and after, the reason, whether the four FBI
/// conditions were confirmed, and the case whose closure set it, if any. A null code means
/// N = Not Applicable.
/// </summary>
public sealed record IncidentExceptionalClearanceChangedDomainEvent(
    Guid IncidentId,
    string? PreviousCode,
    DateOnly? PreviousDate,
    string? Code,
    DateOnly? Date,
    bool ConditionsConfirmed,
    string? Reason,
    Guid? CaseId,
    Guid UserId) : DomainEvent;

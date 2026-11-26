namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An incident's exceptional clearance (NIBRS DE 4 and DE 5) was set, replaced or removed. The
/// audit trail records it with the values before and after, the reason, whether the four FBI
/// conditions were confirmed and by whom (the investigator who asked for the case's closure when a
/// supervisor approved it), and the case whose closure set it, if any. A null code means
/// N = Not Applicable. <paramref name="SelfApproved"/> marks a direct change by the case's own
/// investigator, which only an agency that allows self-approval permits.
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
    Guid UserId,
    Guid? ConditionsConfirmedByUserId,
    bool SelfApproved = false) : DomainEvent;

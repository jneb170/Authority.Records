
namespace Modules.Records.Domain.DomainEvents;

/// <param name="ReportedOnUtc">
/// When the incident was reported (post-MVP item 2), with its #134 offset, so the create's audit row shows a time the
/// writer entered. Absent from older payloads, so a replay reads null.
/// </param>
public sealed record IncidentCreatedDomainEvent(
    Guid IncidentId,
    Guid UserId,
    DateTime? ReportedOnUtc = null,
    short? ReportedOnOffsetMinutes = null)
    : DomainEvent;




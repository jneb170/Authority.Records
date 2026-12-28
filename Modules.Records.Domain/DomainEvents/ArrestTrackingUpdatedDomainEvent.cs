namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An arrest's booking or state numbers changed (post-MVP item 5). Carries which fields changed, not their values: a SID
/// identifies the person in the state's criminal history file, so the outbox and the audit trail do not hold it.
/// </summary>
public sealed record ArrestTrackingUpdatedDomainEvent(
    Guid TrackingId, Guid ArrestId, Guid JurisdictionId, Guid AgencyId, IReadOnlyList<string> ChangedFields, Guid UserId) : DomainEvent;

using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when editable details on an incident are updated.
/// Carries the full <see cref="IncidentDetails"/> — never add individual field params here. The time fields
/// beside <c>OccurredOn</c> are the exception: #134 adds its offset and the record's zone, absent from payloads
/// written before it, so a replay reads them as null.
/// </summary>
public sealed record IncidentDetailsUpdatedDomainEvent(
    Guid            IncidentId,
    IncidentDetails Details,
    DateTime?       OccurredOn = null,
    Guid?           LocationId = null,
    Guid?           ModifiedBy = null,
    short?          OccurredOnOffsetMinutes = null,
    string?         TimeZoneId = null) : DomainEvent;

namespace Modules.Records.Domain.DomainEvents;

public sealed record ArrestDetailsUpdatedDomainEvent(
    Guid     ArrestId,
    Guid?    NameId,
    DateTime ArrestedAt,
    Guid?    ArrestTypeId,
    string   ArrestNum,
    Guid?    PrimaryIncidentId,
    Guid?    LocationId,
    Guid?    ModifiedBy,
    // #134 step 2, beside ArrestedAt. Absent from payloads written before it, so a replay reads them as null.
    DateTime? ArrestedAtUtc = null,
    short?    ArrestedAtOffsetMinutes = null,
    string?   TimeZoneId = null,
    bool      ArrestedAtTimeUnknown = false) : DomainEvent;

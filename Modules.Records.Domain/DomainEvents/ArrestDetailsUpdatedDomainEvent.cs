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
    bool      ArrestedAtTimeUnknown = false,
    // #134: true on every payload written since the time columns were (step 2), so a payload whose TimeZoneId is
    // null because its writer had no agency zone (the record's time columns were cleared for the backfill) is told
    // apart from an older payload that has no time columns at all. Absent from older payloads, so a replay reads false.
    bool      CarriesRecordTime = false) : DomainEvent;

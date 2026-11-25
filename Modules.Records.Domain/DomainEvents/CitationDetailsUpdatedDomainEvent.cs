namespace Modules.Records.Domain.DomainEvents;

public sealed record CitationDetailsUpdatedDomainEvent(
    Guid     CitationId,
    string   Description,
    DateTime IssueDate,
    Guid?    CourtId,
    string   CitationNum,
    Guid?    DefendantNameId,
    Guid?    LocationId,
    Guid?    ModifiedBy,
    // #134 step 2, beside IssueDate. Absent from payloads written before it, so a replay reads them as null.
    DateTime? IssuedAtUtc = null,
    short?    IssuedAtOffsetMinutes = null,
    string?   TimeZoneId = null,
    string?   CourtAppearanceTimeZoneId = null,
    bool      IssuedAtTimeUnknown = false,
    // #134: true on every payload written since the time columns were (step 2), so a payload whose TimeZoneId is
    // null because its writer had no agency zone (the record's time columns were cleared for the backfill) is told
    // apart from an older payload that has no time columns at all. Absent from older payloads, so a replay reads false.
    bool      CarriesRecordTime = false) : DomainEvent;

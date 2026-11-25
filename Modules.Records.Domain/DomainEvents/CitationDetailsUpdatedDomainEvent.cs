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
    bool      IssuedAtTimeUnknown = false) : DomainEvent;

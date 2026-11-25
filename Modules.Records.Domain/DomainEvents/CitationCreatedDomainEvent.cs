namespace Modules.Records.Domain.DomainEvents;

public sealed record CitationCreatedDomainEvent(
    Guid CitationId,
    Guid JurisdictionId,
    string Description,
    DateTime IssueDate,
    string CitationNum,
    // #134 step 2, beside IssueDate. Absent from payloads written before it, so a replay reads them as null.
    DateTime? IssuedAtUtc = null,
    short? IssuedAtOffsetMinutes = null,
    string? TimeZoneId = null,
    string? CourtAppearanceTimeZoneId = null,
    bool IssuedAtTimeUnknown = false)
    : DomainEvent;

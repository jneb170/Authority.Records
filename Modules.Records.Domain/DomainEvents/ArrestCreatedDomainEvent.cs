namespace Modules.Records.Domain.DomainEvents;

public sealed record ArrestCreatedDomainEvent(
    Guid ArrestId,
    Guid JurisdictionId,
    Guid? NameId,
    DateTime ArrestedAt,
    string ArrestNum,
    Guid? PrimaryIncidentId,
    // #134 step 2, beside ArrestedAt. Absent from payloads written before it, so a replay reads them as null.
    DateTime? ArrestedAtUtc = null,
    short? ArrestedAtOffsetMinutes = null,
    string? TimeZoneId = null,
    bool ArrestedAtTimeUnknown = false,
    // 1.25 PR 8: the type given with the create. Absent from payloads written before it, so a replay reads null.
    Guid? ArrestTypeId = null)
    : DomainEvent;

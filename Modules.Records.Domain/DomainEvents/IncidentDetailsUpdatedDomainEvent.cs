using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when editable details on an incident are updated.
/// Carries the full <see cref="IncidentDetails"/> — never add individual field params here. The time fields
/// beside <c>OccurredOn</c> are the exception: #134 adds its offset and the record's zone, and post-MVP item 2 the
/// span's end and the report time, absent from payloads written before them, so a replay reads them as null.
/// </summary>
public sealed record IncidentDetailsUpdatedDomainEvent(
    Guid            IncidentId,
    IncidentDetails Details,
    DateTime?       OccurredOn = null,
    Guid?           LocationId = null,
    Guid?           ModifiedBy = null,
    short?          OccurredOnOffsetMinutes = null,
    string?         TimeZoneId = null,
    // #134: true on every payload written since the time columns were (step 2), so a payload whose TimeZoneId is
    // null because its writer had no agency zone (the record's time columns were cleared for the backfill) is told
    // apart from an older payload that has no time columns at all. Absent from older payloads, so a replay reads false.
    bool            CarriesRecordTime = false,
    // Post-MVP item 2: the end of the occurrence and when it was reported, with their #134 offsets, so the change row
    // (the event's payload) shows them as it shows OccurredOn. Absent from older payloads, so a replay reads null.
    DateTime?       OccurredToUtc = null,
    short?          OccurredToOffsetMinutes = null,
    DateTime?       ReportedOnUtc = null,
    short?          ReportedOnOffsetMinutes = null) : DomainEvent;

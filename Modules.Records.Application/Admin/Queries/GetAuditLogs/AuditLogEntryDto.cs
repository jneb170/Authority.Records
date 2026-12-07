namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <param name="RecordNumber">The audited record's number, with its <paramref name="NavigationUrl"/>; null when the
/// record has none, or it was deleted and the reader may not see deleted records of its type (roadmap 1.3, D30).</param>
/// <param name="RecordDeleted">True when the audited record is deleted. The row itself stays (the audit trail is never
/// filtered by deletion); its number and link are withheld from a reader who may not see the deleted record, who is
/// shown "deleted record" instead.</param>
/// <param name="RecordRestricted">True when the row is about a restricted record the reader may not see (roadmap 1.3,
/// PR 4c): its time, user, record type, action and number are shown; its message, payload and link are withheld.</param>
/// <param name="VictimPseudonymWithheld">True when the row is tied to an incident with a victim pseudonym in force whose
/// victim's name the reader may not see (roadmap 1.27 PR 3): its message and payload are withheld; its number and link stay.</param>
public sealed record AuditLogEntryDto(
    Guid Id,
    DateTime OccurredOnUtc,
    string Severity,
    string RecordType,
    long? RecordNumber,
    string? NavigationUrl,
    string ActionType,
    string EventType,
    Guid? JurisdictionId,
    Guid AggregateId,
    long AggregateVersion,
    Guid? UserId,
    string ActorDisplayName,
    string Message,
    string Payload,
    bool RecordDeleted = false,
    bool RecordRestricted = false,
    bool VictimPseudonymWithheld = false);

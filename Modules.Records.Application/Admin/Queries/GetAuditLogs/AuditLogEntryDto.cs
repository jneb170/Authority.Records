namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <param name="RecordNumber">The audited record's number, with its <paramref name="NavigationUrl"/>; null when the
/// record has none, or it was deleted and the reader may not see deleted records of its type (roadmap 1.3, D30).</param>
/// <param name="RecordDeleted">True when the audited record is deleted. The row itself stays (the audit trail is never
/// filtered by deletion); its number and link are withheld from a reader who may not see the deleted record, who is
/// shown "deleted record" instead.</param>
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
    bool RecordDeleted = false);

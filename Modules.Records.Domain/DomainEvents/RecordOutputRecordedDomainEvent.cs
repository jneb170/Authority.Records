namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A print or export of police records was recorded in the output log (roadmap 1.7): an audited dissemination of
/// criminal justice information, or, with <see cref="Outcome"/> "Refused", an attempt that was refused. The audit
/// entry is written from it; the aggregate is the <see cref="Entities.RecordOutput"/>, and <see cref="SubjectId"/>
/// names the record printed so its own history can show the print.
/// </summary>
public sealed record RecordOutputRecordedDomainEvent(
    Guid OutputId,
    int Year,
    long Number,
    string Kind,
    string Outcome,
    string OutputType,
    string Format,
    string? SubjectRecordType,
    Guid? SubjectId,
    long? SubjectRecordNumber,
    string? Sections,
    string? Recipient,
    string? FilterDescription,
    int? RowCount,
    int? WithheldCount,
    Guid UserId)
    : DomainEvent;

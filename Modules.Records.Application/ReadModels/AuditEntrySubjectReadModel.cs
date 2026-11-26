using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// One of the records an audit row is about (roadmap 1.4, D12): a record a search returned, a record an export
/// contained, or one of several a request named. Table <c>AuditEntrySubjects</c>, removed with its row by retention.
/// </summary>
public sealed class AuditEntrySubjectReadModel
{
    public long Id { get; private set; }
    public Guid AuditEntryId { get; private set; }

    /// <summary>The record's place in the list, from 0: a search's order of results.</summary>
    public int Ordinal { get; private set; }

    public string RecordType { get; private set; } = string.Empty;
    public Guid? RecordId { get; private set; }
    public long? RecordNumber { get; private set; }

    private AuditEntrySubjectReadModel() { }

    internal static AuditEntrySubjectReadModel Create(Guid auditEntryId, int ordinal, AuditSubject subject) => new()
    {
        AuditEntryId = auditEntryId,
        Ordinal = ordinal,
        RecordType = subject.RecordType.Length <= 64 ? subject.RecordType : subject.RecordType[..64],
        RecordId = subject.RecordId,
        RecordNumber = subject.RecordNumber,
    };
}

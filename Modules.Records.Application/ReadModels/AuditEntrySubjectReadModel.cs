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

    /// <summary>Takes the record off the list (roadmap 1.20 PR 9), as <see cref="AuditLogReadModel.Empty"/> does with the row's own. Its place and its kind stay.</summary>
    public void Empty() => (RecordId, RecordNumber) = (null, null);

    /// <summary>The record type as its column holds it (64 characters).</summary>
    private static string BoundRecordType(string recordType) => recordType.Length <= 64 ? recordType : recordType[..64];

    internal static AuditEntrySubjectReadModel Create(Guid auditEntryId, int ordinal, AuditSubject subject) => new()
    {
        AuditEntryId = auditEntryId,
        Ordinal = ordinal,
        RecordType = BoundRecordType(subject.RecordType),
        RecordId = subject.RecordId,
        RecordNumber = subject.RecordNumber,
    };
}

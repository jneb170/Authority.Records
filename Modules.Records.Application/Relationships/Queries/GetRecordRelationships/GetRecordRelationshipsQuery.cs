using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Relationships.Queries.GetRecordRelationships;

[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record GetRecordRelationshipsQuery(string RecordType, long RecordNumber)
    : IRequest<RecordRelationshipsDto?>, IAuditSubjectSource
{
    /// <summary>The record whose related records are shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ByNumber(AuditSubjects.FromOwnerType(RecordType), RecordNumber)];
}

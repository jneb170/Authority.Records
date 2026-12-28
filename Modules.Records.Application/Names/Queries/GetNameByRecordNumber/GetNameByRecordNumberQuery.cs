using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNameByRecordNumber;

[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(RecordNumber), OpensRecord = true)]
public sealed record GetNameByRecordNumberQuery(long RecordNumber) : IRequest<NameDto?>;

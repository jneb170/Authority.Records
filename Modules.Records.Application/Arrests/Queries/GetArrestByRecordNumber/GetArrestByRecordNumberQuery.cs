using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;

[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(RecordNumber), OpensRecord = true)]
public sealed record GetArrestByRecordNumberQuery(long RecordNumber) : IRequest<ArrestDto?>;

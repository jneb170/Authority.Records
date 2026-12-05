using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(RecordNumber), OpensRecord = true)]
public sealed record GetCitationByRecordNumberQuery(long RecordNumber) : IRequest<CitationDto?>;

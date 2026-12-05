using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationById;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId), OpensRecord = true)]
public sealed record GetCitationByIdQuery(Guid CitationId) : IRequest<CitationDto?>;

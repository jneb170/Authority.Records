using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetIncidentsByCitationQuery(Guid CitationId) : IRequest<IReadOnlyList<IncidentCitationLinkDto>>;

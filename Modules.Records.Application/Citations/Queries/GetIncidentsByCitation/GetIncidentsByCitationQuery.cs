using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;

/// <summary>
/// The incidents the citation is linked to. Refused to a reader who cannot read incidents, whose list would otherwise
/// read as none (roadmap 1.3).
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetIncidentsByCitationQuery(Guid CitationId) : IRequest<IReadOnlyList<IncidentCitationLinkDto>>;

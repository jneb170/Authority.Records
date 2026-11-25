using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;

[RequiresPermission(Permissions.CitationRead)]
public sealed record GetIncidentsByCitationQuery(Guid CitationId) : IRequest<IReadOnlyList<IncidentCitationLinkDto>>;

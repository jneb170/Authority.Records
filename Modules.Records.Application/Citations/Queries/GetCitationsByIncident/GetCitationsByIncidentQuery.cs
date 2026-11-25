using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByIncident;

[RequiresPermission(Permissions.CitationRead)]
public sealed record GetCitationsByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<CitationDto>>;

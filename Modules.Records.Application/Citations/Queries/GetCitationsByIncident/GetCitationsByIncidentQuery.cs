using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetCitationsByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<CitationDto>>;

using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetArrestsByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<ArrestDto>>;

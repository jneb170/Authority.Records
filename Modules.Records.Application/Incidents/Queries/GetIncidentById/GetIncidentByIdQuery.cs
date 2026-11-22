using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentById;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetIncidentByIdQuery(Guid IncidentId) : IRequest<IncidentDto?>;

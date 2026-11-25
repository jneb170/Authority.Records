using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentById;

[RequiresPermission(Permissions.IncidentRead)]
public sealed record GetIncidentByIdQuery(Guid IncidentId) : IRequest<IncidentDto?>;

using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;

[RequiresPermission(Permissions.ArrestRead)]
public sealed record GetArrestsByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<ArrestDto>>;

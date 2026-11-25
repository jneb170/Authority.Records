using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationById;

[RequiresPermission(Permissions.LocationRead)]
public sealed record GetLocationByIdQuery(Guid Id) : IRequest<LocationDto?>;

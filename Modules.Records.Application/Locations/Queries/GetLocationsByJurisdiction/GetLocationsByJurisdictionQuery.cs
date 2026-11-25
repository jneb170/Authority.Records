using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationsByJurisdiction;

[RequiresPermission(Permissions.LocationRead)]
public sealed record GetLocationsByJurisdictionQuery : IRequest<IReadOnlyList<LocationDto>>;

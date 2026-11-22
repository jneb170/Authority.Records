using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationsByJurisdiction;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetLocationsByJurisdictionQuery : IRequest<IReadOnlyList<LocationDto>>;

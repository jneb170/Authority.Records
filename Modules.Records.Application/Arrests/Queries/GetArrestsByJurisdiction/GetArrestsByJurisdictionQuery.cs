using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetArrestsByJurisdictionQuery : IRequest<IReadOnlyList<ArrestDto>>;

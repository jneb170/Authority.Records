using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetNamesByJurisdictionQuery : IRequest<IReadOnlyList<NameDto>>;

using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNameById;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetNameByIdQuery(Guid Id) : IRequest<NameDto?>;

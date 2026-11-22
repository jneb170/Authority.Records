using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestById;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetArrestByIdQuery(Guid ArrestId) : IRequest<ArrestDto?>;

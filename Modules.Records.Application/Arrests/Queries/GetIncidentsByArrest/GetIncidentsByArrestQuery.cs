using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetIncidentsByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<IncidentArrestLinkDto>>;

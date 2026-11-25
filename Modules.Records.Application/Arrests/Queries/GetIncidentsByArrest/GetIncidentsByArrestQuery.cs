using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;

[RequiresPermission(Permissions.ArrestRead)]
public sealed record GetIncidentsByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<IncidentArrestLinkDto>>;

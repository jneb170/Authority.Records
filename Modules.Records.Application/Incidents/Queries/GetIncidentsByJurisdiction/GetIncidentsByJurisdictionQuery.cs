using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;

[RequiresPermission(Permissions.IncidentRead)]
public sealed record GetIncidentsByJurisdictionQuery(Guid JurisdictionId) : IRequest<IReadOnlyList<IncidentDto>>;

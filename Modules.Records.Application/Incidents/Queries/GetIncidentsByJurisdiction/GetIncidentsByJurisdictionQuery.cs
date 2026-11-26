using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;

[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.List)]
public sealed record GetIncidentsByJurisdictionQuery(Guid JurisdictionId) : IRequest<IReadOnlyList<IncidentDto>>;

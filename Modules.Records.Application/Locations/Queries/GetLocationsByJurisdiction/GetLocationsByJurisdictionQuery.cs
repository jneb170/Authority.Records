using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationsByJurisdiction;

[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.List)]
public sealed record GetLocationsByJurisdictionQuery : IRequest<IReadOnlyList<LocationDto>>;

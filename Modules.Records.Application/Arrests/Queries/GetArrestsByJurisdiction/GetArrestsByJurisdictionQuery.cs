using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;

[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.List)]
public sealed record GetArrestsByJurisdictionQuery : IRequest<IReadOnlyList<ArrestDto>>;

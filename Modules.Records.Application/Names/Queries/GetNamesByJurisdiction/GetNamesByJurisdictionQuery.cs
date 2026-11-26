using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;

[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.List)]
public sealed record GetNamesByJurisdictionQuery : IRequest<IReadOnlyList<NameDto>>;

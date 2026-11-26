using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByJurisdiction;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.List)]
public sealed record GetCitationsByJurisdictionQuery : IRequest<IReadOnlyList<CitationDto>>;

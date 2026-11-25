using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;

[RequiresPermission(Permissions.NameRead)]
public sealed record GetNamesByJurisdictionQuery : IRequest<IReadOnlyList<NameDto>>;

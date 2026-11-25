using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;

[RequiresPermission(Permissions.ArrestRead)]
public sealed record GetArrestsByJurisdictionQuery : IRequest<IReadOnlyList<ArrestDto>>;

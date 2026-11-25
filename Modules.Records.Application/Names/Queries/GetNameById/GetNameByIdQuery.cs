using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNameById;

[RequiresPermission(Permissions.NameRead)]
public sealed record GetNameByIdQuery(Guid Id) : IRequest<NameDto?>;

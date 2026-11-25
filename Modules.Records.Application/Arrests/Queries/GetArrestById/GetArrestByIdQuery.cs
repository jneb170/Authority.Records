using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestById;

[RequiresPermission(Permissions.ArrestRead)]
public sealed record GetArrestByIdQuery(Guid ArrestId) : IRequest<ArrestDto?>;

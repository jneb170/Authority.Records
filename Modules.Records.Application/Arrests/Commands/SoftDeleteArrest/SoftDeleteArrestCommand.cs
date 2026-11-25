using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;

[RequiresPermission(Permissions.ArrestDelete)]
public sealed record SoftDeleteArrestCommand(Guid ArrestId) : IRequest;

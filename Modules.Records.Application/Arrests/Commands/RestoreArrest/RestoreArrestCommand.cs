using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.RestoreArrest;

[RequiresPermission(Permissions.ArrestDelete)]
public sealed record RestoreArrestCommand(Guid ArrestId) : IRequest;

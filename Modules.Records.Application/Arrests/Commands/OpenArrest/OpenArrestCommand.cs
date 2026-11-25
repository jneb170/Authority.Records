using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.OpenArrest;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record OpenArrestCommand(Guid ArrestId) : IRequest;

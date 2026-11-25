using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.FinalizeArrest;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record FinalizeArrestCommand(Guid ArrestId) : IRequest;

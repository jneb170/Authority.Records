using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.AcquireLocationLock;

[RequiresPermission(Permissions.LocationWrite)]
public sealed record AcquireLocationLockCommand(Guid LocationId) : IRequest;

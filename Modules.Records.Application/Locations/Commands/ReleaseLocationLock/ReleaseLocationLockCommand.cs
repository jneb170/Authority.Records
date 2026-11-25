using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.ReleaseLocationLock;

[RequiresPermission(Permissions.LocationWrite)]
public sealed record ReleaseLocationLockCommand(Guid LocationId) : IRequest;

using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.RenewLocationLock
{
    [RequiresPermission(Permissions.LocationWrite)]
    public sealed record RenewLocationLockCommand(Guid LocationId) : IRequest;
}

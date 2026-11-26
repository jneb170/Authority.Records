using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.RenewLocationLock
{
    [RequiresPermission(Permissions.LocationWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewLocationLockCommand(Guid LocationId) : IRequest;
}

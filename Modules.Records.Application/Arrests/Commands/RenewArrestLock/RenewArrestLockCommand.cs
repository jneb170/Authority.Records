using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.RenewArrestLock
{
    [RequiresPermission(Permissions.ArrestWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewArrestLockCommand(Guid ArrestId) : IRequest;
}

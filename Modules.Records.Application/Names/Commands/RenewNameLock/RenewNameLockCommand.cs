using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.RenewNameLock
{
    [RequiresPermission(Permissions.NameWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewNameLockCommand(Guid NameId) : IRequest;
}

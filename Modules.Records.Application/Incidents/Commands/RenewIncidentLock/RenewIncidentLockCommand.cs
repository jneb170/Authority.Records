using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RenewIncidentLock
{
    [RequiresPermission(Permissions.IncidentWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewIncidentLockCommand(Guid IncidentId) : IRequest;
}

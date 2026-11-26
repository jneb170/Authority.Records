using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.RenewCitationLock
{
    [RequiresPermission(Permissions.CitationWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewCitationLockCommand(Guid CitationId) : IRequest;
}

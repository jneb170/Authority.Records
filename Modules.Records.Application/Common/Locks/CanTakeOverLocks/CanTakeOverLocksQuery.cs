using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Locks.CanTakeOverLocks;

/// <summary>
/// Whether the current user's roles are among the agency's <c>LockTakeoverRoles</c> (issue #127).
/// Pages use it to show "Take over lock"; the TakeOver*Lock handlers check the same setting again.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record CanTakeOverLocksQuery : IRequest<bool>;

public sealed class CanTakeOverLocksHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser)
    : IRequestHandler<CanTakeOverLocksQuery, bool>
{
    public Task<bool> Handle(CanTakeOverLocksQuery request, CancellationToken cancellationToken) =>
        LockTakeoverRoles.IsPermittedAsync(db, currentUser, tenantProvider.GetAgencyId(), cancellationToken);
}

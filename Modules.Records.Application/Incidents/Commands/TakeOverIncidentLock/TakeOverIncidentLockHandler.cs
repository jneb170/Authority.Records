using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;

/// <summary>
/// Takes over another user's live lock on an incident (issue #127), once every check of
/// <see cref="LockTakeover.EnsureAllowedAsync{T}"/> has passed; <c>CanTakeOverRecordLockQuery</c> runs the same ones.
/// </summary>
public sealed class TakeOverIncidentLockHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<TakeOverIncidentLockCommand>
{
    public async Task Handle(TakeOverIncidentLockCommand request, CancellationToken cancellationToken)
    {
        LockTakeover.EnsureMayTakeOver(currentUser);
        var record = await LockTakeover.FindAsync(dbContext.Incidents, request.IncidentId, tenantProvider, cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var grant = await LockTakeover.EnsureAllowedAsync(
            record, new LockTakeoverServices(dbContext, tenantProvider, modificationContext, currentUser, users),
            request.ExpectedHolderUserId, cancellationToken);
        record.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);

        await LockTakeover.SaveAsync(dbContext, cancellationToken);
    }
}

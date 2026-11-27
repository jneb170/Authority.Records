using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;

/// <summary>
/// Takes over another user's live lock on an arrest (issue #127), once every check of
/// <see cref="LockTakeover.EnsureAllowedAsync{T}"/> has passed; <c>CanTakeOverRecordLockQuery</c> runs the same ones.
/// </summary>
public sealed class TakeOverArrestLockHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<TakeOverArrestLockCommand>
{
    public async Task Handle(TakeOverArrestLockCommand request, CancellationToken cancellationToken)
    {
        LockTakeover.EnsureMayTakeOver(currentUser);
        var record = await LockTakeover.FindAsync(dbContext.Arrests, request.ArrestId, tenantProvider, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        var grant = await LockTakeover.EnsureAllowedAsync(
            record, new LockTakeoverServices(dbContext, tenantProvider, modificationContext, currentUser, users),
            request.ExpectedHolderUserId, cancellationToken);
        record.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);

        await LockTakeover.SaveAsync(dbContext, cancellationToken);
    }
}

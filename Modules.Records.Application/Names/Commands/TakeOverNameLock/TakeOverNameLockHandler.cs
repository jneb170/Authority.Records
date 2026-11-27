using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Names.Commands.TakeOverNameLock;

/// <summary>
/// Takes over another user's live lock on a name (issue #127), once every check of
/// <see cref="LockTakeover.EnsureAllowedAsync{T}"/> has passed; <c>CanTakeOverRecordLockQuery</c> runs the same ones.
/// </summary>
public sealed class TakeOverNameLockHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<TakeOverNameLockCommand>
{
    public async Task Handle(TakeOverNameLockCommand request, CancellationToken cancellationToken)
    {
        LockTakeover.EnsureMayTakeOver(currentUser);
        var record = await LockTakeover.FindAsync(dbContext.Names, request.NameId, tenantProvider, cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        var grant = await LockTakeover.EnsureAllowedAsync(
            record, new LockTakeoverServices(dbContext, tenantProvider, modificationContext, currentUser, users),
            request.ExpectedHolderUserId, cancellationToken);
        record.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);

        await LockTakeover.SaveAsync(dbContext, cancellationToken);
    }
}

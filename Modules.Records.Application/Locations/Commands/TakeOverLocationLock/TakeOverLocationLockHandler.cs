using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Commands.TakeOverLocationLock;

/// <summary>
/// Takes over another user's live lock on a location (issue #127), once every check of
/// <see cref="LockTakeover.EnsureAllowedAsync{T}"/> has passed; <c>CanTakeOverRecordLockQuery</c> runs the same ones.
/// </summary>
public sealed class TakeOverLocationLockHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<TakeOverLocationLockCommand>
{
    public async Task Handle(TakeOverLocationLockCommand request, CancellationToken cancellationToken)
    {
        LockTakeover.EnsureMayTakeOver(currentUser);
        var record = await LockTakeover.FindAsync(dbContext.Locations, request.LocationId, tenantProvider, cancellationToken)
            ?? throw new InvalidOperationException("Location record not found.");

        var grant = await LockTakeover.EnsureAllowedAsync(
            record, new LockTakeoverServices(dbContext, tenantProvider, modificationContext, currentUser, users),
            request.ExpectedHolderUserId, cancellationToken);
        record.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout, grant.AgencyId);

        await LockTakeover.SaveAsync(dbContext, cancellationToken);
    }
}

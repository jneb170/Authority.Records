using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.TakeOverCitationLock;

/// <summary>
/// Takes over another user's live lock on a citation (issue #127), once every check of
/// <see cref="LockTakeover.EnsureAllowedAsync{T}"/> has passed; <c>CanTakeOverRecordLockQuery</c> runs the same ones.
/// </summary>
public sealed class TakeOverCitationLockHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<TakeOverCitationLockCommand>
{
    public async Task Handle(TakeOverCitationLockCommand request, CancellationToken cancellationToken)
    {
        LockTakeover.EnsureMayTakeOver(currentUser);
        var record = await LockTakeover.FindAsync(dbContext.Citations, request.CitationId, tenantProvider, cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        var grant = await LockTakeover.EnsureAllowedAsync(
            record, new LockTakeoverServices(dbContext, tenantProvider, modificationContext, currentUser, users),
            request.ExpectedHolderUserId, cancellationToken);
        record.TakeOverLock(grant.Context, request.Reason, grant.LockTimeout);

        await LockTakeover.SaveAsync(dbContext, cancellationToken);
    }
}

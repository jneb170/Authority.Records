using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Commands.TakeOverLocationLock;

public sealed class TakeOverLocationLockHandler : IRequestHandler<TakeOverLocationLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public TakeOverLocationLockHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
    }

    public async Task Handle(TakeOverLocationLockCommand request, CancellationToken cancellationToken)
    {
        var location = await _dbContext.Locations
            .FirstOrDefaultAsync(r =>
                r.Id == request.LocationId &&
                r.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Location record not found.");

        var agencyId = _tenantProvider.GetAgencyId();
        var context = await LockTakeover.AuthorizeAsync(
            _dbContext, _currentUser, _modificationContext, agencyId, cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, agencyId, cancellationToken);
        if (location.IsLockActive(lockTimeout))
            LockTakeover.EnsureHolderInAgency(location.LockedByAgencyId, agencyId);
        location.TakeOverLock(context, request.Reason, lockTimeout, agencyId);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }
}

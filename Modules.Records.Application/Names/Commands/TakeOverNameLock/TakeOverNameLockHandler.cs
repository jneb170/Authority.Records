using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Names.Commands.TakeOverNameLock;

public sealed class TakeOverNameLockHandler : IRequestHandler<TakeOverNameLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly IUserLookupService _users;

    public TakeOverNameLockHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser,
        IUserLookupService users)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
        _users = users;
    }

    public async Task Handle(TakeOverNameLockCommand request, CancellationToken cancellationToken)
    {
        var name = await _dbContext.Names
            .FirstOrDefaultAsync(r =>
                r.Id == request.NameId &&
                r.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        var agencyId = _tenantProvider.GetAgencyId();
        var context = await LockTakeover.AuthorizeAsync(
            _dbContext, _currentUser, _modificationContext, agencyId, cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, agencyId, cancellationToken);
        await LockTakeover.EnsureHolderInAgencyAsync(
            _users, name.GetActiveLockHolder(lockTimeout), agencyId, cancellationToken);
        name.TakeOverLock(context, request.Reason, lockTimeout);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }
}

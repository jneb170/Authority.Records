using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;

public sealed class TakeOverArrestLockHandler : IRequestHandler<TakeOverArrestLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public TakeOverArrestLockHandler(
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

    public async Task Handle(TakeOverArrestLockCommand request, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(r =>
                r.Id == request.ArrestId &&
                r.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        var agencyId = _tenantProvider.GetAgencyId();
        var context = await LockTakeover.AuthorizeAsync(
            _dbContext, _currentUser, _modificationContext, agencyId, cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, agencyId, cancellationToken);
        arrest.TakeOverLock(context, request.Reason, lockTimeout);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }
}

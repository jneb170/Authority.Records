using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.TakeOverCitationLock;

public sealed class TakeOverCitationLockHandler : IRequestHandler<TakeOverCitationLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public TakeOverCitationLockHandler(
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

    public async Task Handle(TakeOverCitationLockCommand request, CancellationToken cancellationToken)
    {
        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(r =>
                r.Id == request.CitationId &&
                r.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        var agencyId = _tenantProvider.GetAgencyId();
        var context = await LockTakeover.AuthorizeAsync(
            _dbContext, _currentUser, _modificationContext, agencyId, cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, agencyId, cancellationToken);
        citation.TakeOverLock(context, request.Reason, lockTimeout);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }
}

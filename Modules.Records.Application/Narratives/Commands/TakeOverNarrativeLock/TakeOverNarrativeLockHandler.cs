using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;

public sealed class TakeOverNarrativeLockHandler : IRequestHandler<TakeOverNarrativeLockCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public TakeOverNarrativeLockHandler(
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

    public async Task Handle(TakeOverNarrativeLockCommand request, CancellationToken cancellationToken)
    {
        var narrative = await _dbContext.Narratives
            .FirstOrDefaultAsync(r =>
                r.Id == request.NarrativeId &&
                r.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Narrative record not found.");

        await AgencyRecordAccess.EnsureCanAccessNarrativeAsync(_dbContext, narrative.Id, cancellationToken);
        await IncidentNarrativeGuard.EnsureCanChangeAsync(
            _dbContext, _currentUser, _tenantProvider.GetUserId(), narrative.Id, narrative.CreatedBy, NarrativeChange.Edit, cancellationToken);

        var agencyId = _tenantProvider.GetAgencyId();
        var context = await LockTakeover.AuthorizeAsync(
            _dbContext, _currentUser, _modificationContext, agencyId, cancellationToken);

        // Narratives use their own, much longer timeout, as AcquireNarrativeLock does.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext,
            agencyId,
            ConfigurationKeys.NarrativeLockTimeoutSeconds,
            ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds,
            cancellationToken);
        if (narrative.IsLockActive(lockTimeout))
            LockTakeover.EnsureHolderInAgency(narrative.LockedByAgencyId, agencyId);
        narrative.TakeOverLock(context, request.Reason, lockTimeout, agencyId);

        await LockTakeover.SaveAsync(_dbContext, cancellationToken);
    }
}

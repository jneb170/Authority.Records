using Modules.Records.Application.Common;
using MediatR;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common.Locks;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;

public sealed class SoftDeleteNarrativeHandler : IRequestHandler<SoftDeleteNarrativeCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public SoftDeleteNarrativeHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task Handle(SoftDeleteNarrativeCommand request, CancellationToken cancellationToken)
    {
        var narrative = await _dbContext.Narratives
            .FirstOrDefaultAsync(n =>
                n.Id == request.NarrativeId &&
                n.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Narrative record not found.");

        await AgencyRecordAccess.EnsureCanAccessNarrativeAsync(_dbContext, narrative.Id, cancellationToken);
        await IncidentNarrativeGuard.EnsureCanChangeAsync(
            _dbContext, _currentUser, _tenantProvider.GetUserId(), narrative.Id, narrative.CreatedBy, NarrativeChange.Remove, cancellationToken);

        // Not while another user edits it under its lock (1.25 PR 6), as an incident's, arrest's or name's delete:
        // their save would then fail with not found. Narratives use their own, longer lock timeout.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext,
            _tenantProvider.GetAgencyId(),
            ConfigurationKeys.NarrativeLockTimeoutSeconds,
            ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds,
            cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(narrative, _tenantProvider.GetUserId(), lockTimeout, "narrative", "deleted");

        narrative.SoftDelete(_tenantProvider.GetUserId());

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

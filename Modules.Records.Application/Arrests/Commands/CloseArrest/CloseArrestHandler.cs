using Modules.Records.Application.Common.Actions;
using MediatR;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Commands.CloseArrest;

public sealed class CloseArrestHandler : IRequestHandler<CloseArrestCommand>, ITransitionCheck<CloseArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ILifecyclePolicy<Arrest> _lifecyclePolicy;

    public CloseArrestHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ILifecyclePolicy<Arrest> lifecyclePolicy)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _lifecyclePolicy = lifecyclePolicy;
    }

    public Task Handle(CloseArrestCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<CloseArrestCommand>.CheckAsync(CloseArrestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(CloseArrestCommand request, bool save, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // The arrest page offers this only to the user editing the arrest; refused under another user's live lock.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, arrest.AgencyId, cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(arrest, _tenantProvider.GetUserId(), lockTimeout, "arrest", "closed");

        // An arrest report the agency reviews closes only once approved (roadmap 1.1 PR 7); force doesn't skip that.
        var review = await Review.ArrestReviewSupport.GetPolicyAsync(_dbContext, arrest.AgencyId, cancellationToken);
        arrest.Close(_modificationContext, _lifecyclePolicy, request.Force, approvalRequiredNow: review.ApprovalRequired);

        // Closing ends the work on the arrest, so it needs the arrest type where the agency requires one, as finalizing does:
        // the save only warns before then (usability item 7, "warn, don't block, on drafts"). Force doesn't skip it. Asked
        // after the arrest's own rules, so a close they refuse says why in their words; nothing is saved on a refusal.
        await ArrestTypeRequirement.EnsureAsync(_dbContext, arrest, ArrestTypeRequirement.CloseCode, "closing", cancellationToken);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

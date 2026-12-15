using Modules.Records.Application.Common.Actions;
using MediatR;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.FinalizeArrest;

public sealed class FinalizeArrestHandler : IRequestHandler<FinalizeArrestCommand>, ITransitionCheck<FinalizeArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public FinalizeArrestHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public Task Handle(FinalizeArrestCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<FinalizeArrestCommand>.CheckAsync(FinalizeArrestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(FinalizeArrestCommand request, bool save, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, arrest.AgencyId, cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(arrest, _tenantProvider.GetUserId(), lockTimeout, "arrest", "finalized");
        // The arrest page offers Finalize on an open arrest, to the user editing it (1.25 slice B: the page's rule). A
        // closed one may be finalized too: an incident closes only once its arrests are final, and an arrest can be
        // closed before it is, so refusing it would leave the incident unable to close.
        if (arrest.Status is not (RecordStatus.Open or RecordStatus.Closed))
            throw new DomainException("arrest.finalize.status", "Only an open or closed arrest can be finalized.");

        // Where the agency reviews arrest reports (roadmap 1.1 PR 7), an open arrest is finalized only once a supervisor has approved it.
        var review = await Review.ArrestReviewSupport.GetPolicyAsync(_dbContext, arrest.AgencyId, cancellationToken);
        var wasFinal = arrest.IsFinalized;
        arrest.Finalize(review.ApprovalRequired);

        // Finalizing is the officer's statement that the arrest is complete, so an open arrest needs the arrest type where
        // the agency requires one: the save only warns before then (usability item 7, "warn, don't block, on drafts").
        // Asked after the arrest's own rules, so a finalize they refuse says why in their words; nothing is saved on a
        // refusal. Not asked of a closed arrest, which cannot be locked to add one (closed before the rule, or before the
        // agency required a type) and which an incident may need final to close, nor of one already final (nothing changes).
        if (arrest.Status == RecordStatus.Open && !wasFinal)
            await ArrestTypeRequirement.EnsureAsync(_dbContext, arrest, ArrestTypeRequirement.FinalizeCode, "finalizing", cancellationToken);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

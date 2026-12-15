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

        // Finalizing is the officer's statement that the arrest is complete, so it needs the arrest type where the agency
        // requires one: the save only warns before then (usability item 7, "warn, don't block, on drafts").
        if (arrest.ArrestTypeId is null && await ArrestTypeRequirement.IsRequiredAsync(_dbContext, arrest.AgencyId, cancellationToken))
            throw new DomainException(ArrestTypeRequirement.FinalizeCode, ArrestTypeRequirement.FinalizeMessage);

        // Where the agency reviews arrest reports (roadmap 1.1 PR 7), an open arrest is finalized only once a supervisor has approved it.
        var review = await Review.ArrestReviewSupport.GetPolicyAsync(_dbContext, arrest.AgencyId, cancellationToken);
        arrest.Finalize(review.ApprovalRequired);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

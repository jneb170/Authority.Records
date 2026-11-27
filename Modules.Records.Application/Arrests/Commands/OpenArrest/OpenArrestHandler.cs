using Modules.Records.Application.Common.Actions;
using MediatR;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Commands.OpenArrest;

public sealed class OpenArrestHandler : IRequestHandler<OpenArrestCommand>, ITransitionCheck<OpenArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ILifecyclePolicy<Arrest> _lifecyclePolicy;

    public OpenArrestHandler(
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

    public Task Handle(OpenArrestCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<OpenArrestCommand>.CheckAsync(OpenArrestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(OpenArrestCommand request, bool save, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // The arrest page offers this only to the user editing the arrest; refused under another user's live lock.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, arrest.AgencyId, cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(arrest, _tenantProvider.GetUserId(), lockTimeout, "arrest", "opened");

        arrest.Open(_modificationContext, _lifecyclePolicy);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

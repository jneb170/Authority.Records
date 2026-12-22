using Modules.Records.Application.Common.Actions;
using MediatR;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;

public sealed class SoftDeleteArrestHandler : IRequestHandler<SoftDeleteArrestCommand>, ITransitionCheck<SoftDeleteArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext? _currentUser;

    public SoftDeleteArrestHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
    }

    public Task Handle(SoftDeleteArrestCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<SoftDeleteArrestCommand>.CheckAsync(SoftDeleteArrestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(SoftDeleteArrestCommand request, bool save, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // Drafts only, then never under another user's live lock (the page offers it only to the user editing the
        // arrest): both in the aggregate, as for incidents.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, arrest.AgencyId, cancellationToken);
        arrest.Delete(_tenantProvider.GetUserId(), lockTimeout);
        // Roadmap 1.11, D26: not while property it records is held in evidence (voiding stays allowed).
        await EvidenceReportGuard.EnsureReportMayBeDeletedAsync(_dbContext, arrest.AgencyId, InvolvementOwnerTypes.Arrest, arrest.Id, cancellationToken);
        // Nor while its prosecution holds evidence of an incident it is linked to (D11).
        var incidentIds = await _dbContext.IncidentArrestLinks.Where(l => l.ArrestId == arrest.Id).Select(l => l.IncidentId).ToListAsync(cancellationToken);
        await EvidenceReportGuard.EnsureProsecutionMayBeUnlinkedAsync(
            _dbContext, _currentUser, arrest.AgencyId, InvolvementOwnerTypes.Arrest, arrest.Id, incidentIds, cancellationToken);

        if (!save)
            return;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

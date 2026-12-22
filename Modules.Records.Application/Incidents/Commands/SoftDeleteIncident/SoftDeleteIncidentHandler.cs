using Modules.Records.Application.Common.Actions;
using MediatR;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;

public sealed class SoftDeleteIncidentHandler : IRequestHandler<SoftDeleteIncidentCommand>, ITransitionCheck<SoftDeleteIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly EvidenceLinkHolds? _linkHolds;
    private readonly TimeProvider _time;

    public SoftDeleteIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        TimeProvider? time = null,
        EvidenceLinkHolds? linkHolds = null)
    {
        _time = time ?? TimeProvider.System;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _linkHolds = linkHolds;
    }

    public Task Handle(SoftDeleteIncidentCommand request, CancellationToken cancellationToken) => RunAsync(request, save: true, cancellationToken);

    /// <summary>Every check the command makes, and the transition on the loaded record, without saving (1.25 PR 10).</summary>
    Task ITransitionCheck<SoftDeleteIncidentCommand>.CheckAsync(SoftDeleteIncidentCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(SoftDeleteIncidentCommand request, bool save, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        // Drafts only, and never while another user holds an active lock (issue #122).
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext, _tenantProvider.GetAgencyId(), cancellationToken);
        incident.Delete(_modificationContext, lockTimeout);
        // Roadmap 1.11, D26: not while property it records is held in evidence (voiding stays allowed).
        await EvidenceReportGuard.EnsureReportMayBeDeletedAsync(_dbContext, incident.AgencyId, InvolvementOwnerTypes.Incident, incident.Id, cancellationToken);
        // Nor while its link to an arrest or a citation holds theirs (D11).
        var linkedIds = await _dbContext.IncidentArrestLinks.Where(l => l.IncidentId == incident.Id).Select(l => l.ArrestId)
            .Concat(_dbContext.IncidentCitationLinks.Where(l => l.IncidentId == incident.Id).Select(l => l.CitationId))
            .ToListAsync(cancellationToken);
        await EvidenceReportGuard.EndLinksAsync(_dbContext, _linkHolds, InvolvementOwnerTypes.Incident, linkedIds, [incident.Id], cancellationToken);

        if (!save)
            return;

        if (request.UndoesSuggestionId is { } suggestionId)
            await Interfaces.Suggestions.SuggestionCompletion.UndoAsync(
                _dbContext, suggestionId, incident, _tenantProvider.GetUserId(), _time.GetUtcNow().UtcDateTime, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

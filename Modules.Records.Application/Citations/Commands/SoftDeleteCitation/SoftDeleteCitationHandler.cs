using MediatR;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.SoftDeleteCitation;

public sealed class SoftDeleteCitationHandler : IRequestHandler<SoftDeleteCitationCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext? _currentUser;

    public SoftDeleteCitationHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(SoftDeleteCitationCommand request, CancellationToken cancellationToken)
    {
        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c =>
                c.Id == request.CitationId &&
                c.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        // The citation page offers Delete only to the user editing the citation (1.25 slice C); refused under another
        // user's live lock, as for arrests, names and locations.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, citation.AgencyId, cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(citation, _tenantProvider.GetUserId(), lockTimeout, "citation", "deleted");

        // Roadmap 1.11, D26: not while property it records is held in evidence (voiding stays allowed).
        await EvidenceReportGuard.EnsureReportMayBeDeletedAsync(_dbContext, citation.AgencyId, InvolvementOwnerTypes.Citation, citation.Id, cancellationToken);
        // Nor while its prosecution holds evidence of an incident it is linked to (D11).
        var incidentIds = await _dbContext.IncidentCitationLinks.Where(l => l.CitationId == citation.Id).Select(l => l.IncidentId).ToListAsync(cancellationToken);
        await EvidenceReportGuard.EnsureProsecutionMayBeUnlinkedAsync(
            _dbContext, _currentUser, citation.AgencyId, InvolvementOwnerTypes.Citation, citation.Id, incidentIds, cancellationToken);
        citation.SoftDelete(_tenantProvider.GetUserId());

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

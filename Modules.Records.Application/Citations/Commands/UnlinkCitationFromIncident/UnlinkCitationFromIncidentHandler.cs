using Modules.Records.Application.Incidents;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common.Extensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;

public sealed class UnlinkCitationFromIncidentHandler : IRequestHandler<UnlinkCitationFromIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly EvidenceLinkHolds? _linkHolds;
    private readonly ICurrentUserContext? _currentUser;

    public UnlinkCitationFromIncidentHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IModificationContext modificationContext, EvidenceLinkHolds? linkHolds = null,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _linkHolds = linkHolds;
        _currentUser = currentUser;
    }

    public async Task Handle(UnlinkCitationFromIncidentCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();

        // The link is reached through this agency's citation (links are not agency-owned), and
        // removing it removes the citation's Arrestee Segment from the incident, so it follows the
        // citation's own edit rules (roadmap 1.2).
        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c => c.Id == request.CitationId, cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        // Unlinking touches the incident, so it must be one the user can read (roadmap 1.3), as for linking.
        if (!await _dbContext.Incidents.AsNoTracking().WhereVisibleTo(_dbContext.Access).AnyAsync(i => i.Id == request.IncidentId, cancellationToken))
            throw new InvalidOperationException("Incident not found.");

        var link = await _dbContext.IncidentCitationLinks
            .FirstOrDefaultAsync(l => l.CitationId == citation.Id && l.IncidentId == request.IncidentId, cancellationToken);

        if (link is null)
            return;

        citation.EnsureCanChangeNibrs(_modificationContext);
        // Not from a voided or archived incident (the conductor's ruling, IncidentLinkRules).
        await IncidentLinkRules.EndLinksAsync(
            _dbContext, _linkHolds, InvolvementOwnerTypes.Citation, citation.Id, [request.IncidentId], cancellationToken);
        // The citation is held as it was read: a save at the same moment that links a field contact to it, which is not asked about below, conflicts with this one.
        _dbContext.TouchConcurrencyToken(citation);
        await CitationPseudonyms.LeaveIncidentsAsync(_dbContext, _currentUser, citation.Id, [request.IncidentId], cancellationToken);

        link.Unlink(userId);
        _dbContext.IncidentCitationLinks.Remove(link);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

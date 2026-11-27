using Modules.Records.Application.Incidents;
using Modules.Records.Application.Common.Extensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations.Commands.LinkCitationToIncident;

public sealed class LinkCitationToIncidentHandler : IRequestHandler<LinkCitationToIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public LinkCitationToIncidentHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(LinkCitationToIncidentCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c => c.Id == request.CitationId, cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        // Roadmap 1.2: a new link reports the citation as an arrestee on the incident
        // (ReportAsArrestee starts true), so linking follows the citation's own edit rules.
        citation.EnsureCanChangeNibrs(_modificationContext);

        // An incident the user cannot read (its module switched off, or a role without incident.read) is not one
        // to link to (roadmap 1.3).
        var incident = await _dbContext.Incidents
            .WhereVisibleTo(_dbContext.Access)
            .FirstOrDefaultAsync(i => i.Id == request.IncidentId, cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var alreadyLinked = await _dbContext.IncidentCitationLinks
            .AnyAsync(l => l.CitationId == request.CitationId && l.IncidentId == request.IncidentId, cancellationToken);

        if (alreadyLinked)
            return;

        // Not to a voided or archived incident (the conductor's ruling, IncidentLinkRules).
        await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, [incident.Id], cancellationToken);

        var link = new IncidentCitationLink(jurisdictionId, request.IncidentId, request.CitationId, userId);
        _dbContext.IncidentCitationLinks.Add(link);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

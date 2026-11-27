using Modules.Records.Application.Incidents;
using Modules.Records.Application.Common.Extensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;

public sealed class LinkArrestToIncidentHandler : IRequestHandler<LinkArrestToIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public LinkArrestToIncidentHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(LinkArrestToIncidentCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // Roadmap 1.2: a new link reports the arrest as an arrestee on the incident (ReportAsArrestee
        // starts true), so linking follows the arrest's own edit rules, as the page save and
        // SetArrestLinkReportingCommand do: free on a draft, the editor's lock afterwards.
        arrest.EnsureCanChangeNibrs(_modificationContext);

        // An incident the user cannot read (its module switched off, or a role without incident.read) is not one
        // to link to (roadmap 1.3).
        var incident = await _dbContext.Incidents
            .WhereVisibleTo(_dbContext.Access)
            .FirstOrDefaultAsync(i => i.Id == request.IncidentId, cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var alreadyLinked = await _dbContext.IncidentArrestLinks
            .AnyAsync(l => l.ArrestId == request.ArrestId && l.IncidentId == request.IncidentId, cancellationToken);

        if (alreadyLinked)
            return;

        // Not to a voided or archived incident (1.25 PR 8).
        await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, [incident.Id], cancellationToken);

        var link = new IncidentArrestLink(jurisdictionId, request.IncidentId, request.ArrestId, userId);
        _dbContext.IncidentArrestLinks.Add(link);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;

public sealed class UnlinkArrestFromIncidentHandler : IRequestHandler<UnlinkArrestFromIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UnlinkArrestFromIncidentHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UnlinkArrestFromIncidentCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();

        var link = await _dbContext.IncidentArrestLinks
            .FirstOrDefaultAsync(l => l.ArrestId == request.ArrestId && l.IncidentId == request.IncidentId, cancellationToken);

        if (link is null)
            return;

        // The incident through its visibility (roadmap 1.3), as the link command finds it, and not a voided or archived
        // one (1.25 PR 8).
        if (!await _dbContext.Incidents.WhereVisibleTo(_dbContext.Access).AnyAsync(i => i.Id == request.IncidentId, cancellationToken))
            throw new InvalidOperationException("Incident not found.");
        await IncidentLinkRules.EnsureLinksMayChangeAsync(_dbContext, [request.IncidentId], cancellationToken);

        link.Unlink(userId);
        _dbContext.IncidentArrestLinks.Remove(link);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

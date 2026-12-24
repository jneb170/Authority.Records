using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents;
using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;

public sealed class UnlinkArrestFromIncidentHandler : IRequestHandler<UnlinkArrestFromIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly EvidenceLinkHolds? _linkHolds;
    private readonly ICurrentUserContext? _currentUser;

    public UnlinkArrestFromIncidentHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IModificationContext modificationContext, EvidenceLinkHolds? linkHolds = null,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _linkHolds = linkHolds;
        _currentUser = currentUser;
    }

    public async Task Handle(UnlinkArrestFromIncidentCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();

        // The link is reached through this agency's arrest (links are not agency-owned), and removing
        // it removes the arrest's Arrestee Segment from the incident, so it follows the arrest's own
        // edit rules (roadmap 1.2).
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // Unlinking touches the incident, so it must be one the user can read (roadmap 1.3), as for linking.
        if (!await _dbContext.Incidents.AsNoTracking().WhereVisibleTo(_dbContext.Access).AnyAsync(i => i.Id == request.IncidentId, cancellationToken))
            throw new InvalidOperationException("Incident not found.");

        var link = await _dbContext.IncidentArrestLinks
            .FirstOrDefaultAsync(l => l.ArrestId == arrest.Id && l.IncidentId == request.IncidentId, cancellationToken);

        if (link is null)
            return;

        arrest.EnsureCanChangeNibrs(_modificationContext);

        // A link to a voided or archived incident stays as it is (1.25 PR 8), as the incident's own records do.
        await IncidentLinkRules.EndLinksAsync(
            _dbContext, _linkHolds, InvolvementOwnerTypes.Arrest, arrest.Id, [request.IncidentId], cancellationToken);
        // The arrest is held as it was read. A save at the same moment that makes another incident primary, and asks nothing since it sees the
        // link, conflicts with this one, and so does one that links a field contact to the arrest, which is not asked about below.
        _dbContext.TouchConcurrencyToken(arrest);
        // The primary incident stays the arrest's without its link, and its pseudonyms with it.
        if (arrest.PrimaryIncidentId != request.IncidentId)
            await ArrestPseudonyms.LeaveIncidentsAsync(_dbContext, _currentUser, arrest.Id, [request.IncidentId], cancellationToken);

        link.Unlink(userId);
        _dbContext.IncidentArrestLinks.Remove(link);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Commands.LinkChargeToArrest;

public sealed class LinkChargeToArrestHandler : IRequestHandler<LinkChargeToArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public LinkChargeToArrestHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(LinkChargeToArrestCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();

        var arrest = await _dbContext.Arrests.FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        var charge = await _dbContext.Charges.FirstOrDefaultAsync(c => c.Id == request.ChargeId, cancellationToken)
            ?? throw new InvalidOperationException("Charge not found.");

        // Re-linking a charge already linked is a no-op, as the save treats it.
        var alreadyLinked = await _dbContext.ArrestChargeLinks.AnyAsync(
            l => l.ArrestId == request.ArrestId && l.ChargeId == request.ChargeId,
            cancellationToken);

        if (alreadyLinked)
            return;

        // A new link is to the agency's own catalog, the one the page's charge search offers (D32): another agency's row
        // in the jurisdiction is not found. It must be active, follow the agency's state, and be in effect on the arrest's
        // date, as the picker offers it.
        var agencyId = _tenantProvider.GetAgencyId();
        if (charge.AgencyId != agencyId)
            throw new InvalidOperationException("Charge not found.");

        if (!charge.IsActive)
            throw new InvalidOperationException("Only active charges can be linked.");

        await ChargeAvailability.EnsureOfferedAsync(_dbContext, agencyId, [charge], cancellationToken);
        await ChargeAvailability.EnsureInEffectAsync(_dbContext, jurisdictionId, agencyId, [charge], DateOnly.FromDateTime(arrest.ArrestedAt), cancellationToken);

        _dbContext.ArrestChargeLinks.Add(new ArrestChargeLink(jurisdictionId, request.ArrestId, request.ChargeId, userId));
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

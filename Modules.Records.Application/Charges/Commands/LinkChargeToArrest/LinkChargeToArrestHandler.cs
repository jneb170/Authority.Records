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

        // The agency's own catalog only (roadmap 1.3, D32): another agency's charge is not found.
        var agencyId = _tenantProvider.GetAgencyId();
        var charge = await _dbContext.Charges.FirstOrDefaultAsync(c => c.Id == request.ChargeId && c.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(ChargeAvailability.NotFoundMessage);

        // Re-linking a charge already linked is a no-op, as the save treats it.
        var alreadyLinked = await _dbContext.ArrestChargeLinks.AnyAsync(
            l => l.ArrestId == request.ArrestId && l.ChargeId == request.ChargeId,
            cancellationToken);

        if (alreadyLinked)
            return;

        // It must be active, follow the agency's state, and be in effect on the arrest's date, as the picker offers it.
        if (!charge.IsActive)
            throw new InvalidOperationException("Only active charges can be linked.");

        await ChargeAvailability.EnsureOfferedAsync(_dbContext, agencyId, [charge], cancellationToken);
        await ChargeAvailability.EnsureInEffectAsync(_dbContext, agencyId, [charge], DateOnly.FromDateTime(arrest.ArrestedAt), "arrest", cancellationToken);

        _dbContext.ArrestChargeLinks.Add(new ArrestChargeLink(jurisdictionId, request.ArrestId, request.ChargeId, userId));
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

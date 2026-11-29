using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Charges.Commands.DeactivateCharge;

public sealed class DeactivateChargeHandler : IRequestHandler<DeactivateChargeCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public DeactivateChargeHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(DeactivateChargeCommand request, CancellationToken cancellationToken)
    {
        // Each agency curates its own catalog (roadmap 1.3, D32): another agency's charge is not found.
        var agencyId = _tenantProvider.GetAgencyId();
        var charge = await _dbContext.Charges.FirstOrDefaultAsync(c => c.Id == request.ChargeId && c.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException("Charge not found.");

        charge.Deactivate();
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

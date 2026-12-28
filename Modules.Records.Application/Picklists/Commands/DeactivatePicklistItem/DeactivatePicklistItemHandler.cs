using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;

public sealed class DeactivatePicklistItemHandler : IRequestHandler<DeactivatePicklistItemCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public DeactivatePicklistItemHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(DeactivatePicklistItemCommand request, CancellationToken cancellationToken)
    {
        var item = await _dbContext.PicklistItems
            .FirstOrDefaultAsync(p =>
                p.Id == request.ItemId &&
                p.JurisdictionId == _tenantProvider.GetJurisdictionId() &&
                // Each agency keeps its own picklists: another agency's item in the jurisdiction is not found.
                p.AgencyId == _tenantProvider.GetAgencyId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Picklist item not found.");

        await RegionPicklists.EnsureNotLockedAsync(_dbContext, item.JurisdictionId, item.PicklistType, cancellationToken);
        item.Deactivate();
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

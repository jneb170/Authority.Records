using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromArrest;

public sealed class UnlinkChargeFromArrestHandler : IRequestHandler<UnlinkChargeFromArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UnlinkChargeFromArrestHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UnlinkChargeFromArrestCommand request, CancellationToken cancellationToken)
    {
        // Every line of the charge: it may stand on several (post-MVP item 5).
        var links = await _dbContext.ArrestChargeLinks
            .Where(l => l.ArrestId == request.ArrestId && l.ChargeId == request.ChargeId)
            .ToListAsync(cancellationToken);
        if (links.Count == 0)
            return;

        var userId = _tenantProvider.GetUserId();
        foreach (var link in links)
            link.Unlink(userId);
        _dbContext.ArrestChargeLinks.RemoveRange(links);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

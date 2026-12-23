using Modules.Records.Application.Picklists;
using Microsoft.EntityFrameworkCore;
using MediatR;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Commands.CreatePicklistItem;

public sealed class CreatePicklistItemHandler : IRequestHandler<CreatePicklistItemCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ISender _sender;

    public CreatePicklistItemHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ISender sender)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _sender = sender;
    }

    public async Task<Guid> Handle(CreatePicklistItemCommand request, CancellationToken cancellationToken)
    {
        PicklistItemRules.EnsureNotRetired(request.PicklistType);
        await RegionPicklists.EnsureNotLockedAsync(_dbContext, _tenantProvider.GetJurisdictionId(), request.PicklistType, cancellationToken);

        // A list's defaults are seeded when it is first read; an item added to a list nobody has read yet would otherwise
        // stand alone, and the defaults would never come (a read seeds them only while the list is empty). The Picklists page
        // always reads first; an HTTP client need not (1.25 PR 14). Seeding first also refuses a default's code below.
        await _sender.Send(new SeedDefaultPicklistItemsCommand(request.PicklistType), cancellationToken);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        // The code is unique in the agency's list (the table's unique index); refused here with a message rather than
        // left to the index, whose refusal would be a server error. An inactive item with the code counts: activate it.
        if (await _dbContext.PicklistItems.AnyAsync(p =>
                p.JurisdictionId == jurisdictionId &&
                p.AgencyId == agencyId &&
                p.PicklistType == request.PicklistType &&
                p.Value == request.Value,
                cancellationToken))
            throw new InvalidOperationException(
                "This list already has an item with that code. Edit it, or activate it if it is inactive.");

        var item = new PicklistItem(
            jurisdictionId,
            agencyId,
            request.PicklistType,
            request.Value,
            request.Label,
            request.SortOrder);

        _dbContext.PicklistItems.Add(item);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return item.Id;
    }
}

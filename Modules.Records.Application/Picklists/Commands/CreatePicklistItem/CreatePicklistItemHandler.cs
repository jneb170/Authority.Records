using Microsoft.EntityFrameworkCore;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Commands.CreatePicklistItem;

public sealed class CreatePicklistItemHandler : IRequestHandler<CreatePicklistItemCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public CreatePicklistItemHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<Guid> Handle(CreatePicklistItemCommand request, CancellationToken cancellationToken)
    {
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

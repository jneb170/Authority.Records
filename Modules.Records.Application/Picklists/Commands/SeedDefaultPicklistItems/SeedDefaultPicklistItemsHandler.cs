using Modules.Records.Application.Picklists;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Application.Configurations;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;

public sealed class SeedDefaultPicklistItemsHandler : IRequestHandler<SeedDefaultPicklistItemsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SeedDefaultPicklistItemsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(SeedDefaultPicklistItemsCommand request, CancellationToken cancellationToken)
    {
        PicklistItemRules.EnsureNotRetired(request.PicklistType);
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        // A list the region publishes starts from the region's items (roadmap 3.11, D31). One the agency already has is the
        // region's to add to, by publishing, so the product's defaults the region left out never come back.
        if (await RegionPicklists.FindAsync(_dbContext, jurisdictionId, request.PicklistType, cancellationToken) is { } regionList)
        {
            await StartFromRegionAsync(regionList, agencyId, cancellationToken);
            return;
        }
        // One the region gave the agency and has stopped publishing stays as the agency has it, for the same reason.
        if (await _dbContext.JurisdictionPicklistCopies.AnyAsync(
                c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.PicklistType == request.PicklistType, cancellationToken))
            return;

        // Protection order types and conditions follow the agency's state (roadmap 1.18, D8): a Texas agency gets the
        // Texas ones, every other state the generic list. Seeding adds only what the agency does not hold, so a state
        // change later adds the new state's items beside the old ones, which the commands then refuse to use.
        var defaults = PicklistDefaults.StateDependent.Contains(request.PicklistType)
            ? PicklistDefaults.For(request.PicklistType, (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State)
            : PicklistDefaults.For(request.PicklistType);

        if (defaults.Count == 0) return;

        var existingValues = await _dbContext.PicklistItems
            .Where(p =>
                p.JurisdictionId == jurisdictionId &&
                p.AgencyId == agencyId &&
                p.PicklistType == request.PicklistType)
            .Select(p => p.Value)
            .ToListAsync(cancellationToken);

        var sortOrder = existingValues.Count;
        foreach (var (value, label) in defaults)
        {
            if (existingValues.Contains(value)) continue;

            var item = new PicklistItem(
                jurisdictionId, agencyId,
                request.PicklistType, value, label,
                sortOrder++, isSystemDefault: true);

            _dbContext.PicklistItems.Add(item);
        }

        await SaveAsync(cancellationToken);
    }

    private async Task StartFromRegionAsync(JurisdictionPicklist list, Guid agencyId, CancellationToken cancellationToken)
    {
        if (await _dbContext.PicklistItems.AnyAsync(
                p => p.JurisdictionId == list.JurisdictionId && p.AgencyId == agencyId && p.PicklistType == list.PicklistType, cancellationToken))
            return;
        var state = (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State;
        RegionPicklists.Start(_dbContext, list.JurisdictionId, agencyId, list.PicklistType, defaults: [], state, list);
        await SaveAsync(cancellationToken);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent request seeded the same picklist type at the same time.
            // The unique constraint violation means the items are already present — this is safe to ignore.
        }
    }
}

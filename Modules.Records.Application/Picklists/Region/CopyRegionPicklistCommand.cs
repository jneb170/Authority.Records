using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Region;

/// <summary>
/// Copies the region's list, as published, into one agency's own (roadmap 3.11, D31), in one save: every change or none, each
/// with its change row in that agency's audit trail as an administrator's own would have. Publishing sends one for each
/// agency, so an agency whose list could not be saved holds up no other. A list the region no longer publishes gives the
/// agency back what a lock had put aside. Returns whether an item was added or changed; copying again changes nothing.
/// </summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record CopyRegionPicklistCommand(string PicklistType, Guid AgencyId) : IRequest<bool>;

public sealed class CopyRegionPicklistHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory)
    : IRequestHandler<CopyRegionPicklistCommand, bool>
{
    public async Task<bool> Handle(CopyRegionPicklistCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        if (await directory.FindAsync(request.AgencyId, cancellationToken) is not { } agency || agency.JurisdictionId != jurisdictionId)
            throw new InvalidOperationException("The agency is not one of the region's.");

        var region = RegionList.Of(await RegionPicklists.FindAsync(db, jurisdictionId, request.PicklistType, cancellationToken));
        var state = (await AgencyStateSettings.GetAsync(db, agency.Id, cancellationToken)).State;
        var items = await db.PicklistItems
            .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agency.Id && p.PicklistType == request.PicklistType)
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var copies = await db.JurisdictionPicklistCopies
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agency.Id && c.PicklistType == request.PicklistType)
            .ToDictionaryAsync(c => c.PicklistItemId, cancellationToken);

        var plan = RegionPicklists.Plan(request.PicklistType, region, state, items.Values, copies.Values);
        if (plan.IsDone)
            return false;

        foreach (var change in plan.Changed)
        {
            Apply(items[change.Item.Id], change);
            if (copies.TryGetValue(change.Item.Id, out var copy))
                copy.Set(change.Copy);
            else
                db.JurisdictionPicklistCopies.Add(new JurisdictionPicklistCopy(
                    jurisdictionId, agency.Id, request.PicklistType, change.Item.Id, change.Copy));
        }
        RegionPicklists.Add(db, jurisdictionId, agency.Id, request.PicklistType, plan.Added);
        await db.SaveChangesAsync(cancellationToken);
        // The first copy of a list the agency already has as it is keeps only the record of what it was given.
        return plan.ChangesItems;
    }

    /// <summary>As the Picklists page changes an item, so the same events, and change rows, are written, for what changed alone.</summary>
    private static void Apply(PicklistItem item, RegionPicklistChange change)
    {
        if (item.Label != change.Label)
            item.UpdateLabel(change.Label);
        if (item.SortOrder != change.SortOrder)
            item.UpdateSortOrder(change.SortOrder);
        if (item.IsActive && !change.IsActive)
            item.Deactivate();
        else if (!item.IsActive && change.IsActive)
            item.Activate();
    }
}

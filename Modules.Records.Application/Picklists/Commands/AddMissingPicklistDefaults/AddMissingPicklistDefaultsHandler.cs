using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Commands.AddMissingPicklistDefaults;

public sealed class AddMissingPicklistDefaultsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<AddMissingPicklistDefaultsCommand, AddMissingPicklistDefaultsResult>
{
    public async Task<AddMissingPicklistDefaultsResult> Handle(AddMissingPicklistDefaultsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        var type = request.PicklistType;
        await RegionPicklists.EnsureNotLockedAsync(db, jurisdictionId, type, cancellationToken);

        var missing = await MissingPicklistDefaults.FindAsync(db, jurisdictionId, agencyId, type, cancellationToken);
        if (missing.Count == 0)
            return new([]);

        var last = await db.PicklistItems
            .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && p.PicklistType == type)
            .MaxAsync(p => p.SortOrder, cancellationToken);
        foreach (var item in missing)
            db.PicklistItems.Add(new PicklistItem(jurisdictionId, agencyId, type, item.Value, item.Label, ++last, isSystemDefault: true));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // The unique index refused a code someone else added at the same moment, and nothing of this was saved. With every one
            // there now, the list has them; with only some, adding again will work. Any other failure surfaces.
            var left = await MissingPicklistDefaults.FindAsync(db, jurisdictionId, agencyId, type, cancellationToken);
            if (left.Count == 0)
                return new([]);
            if (left.Count == missing.Count)
                throw;
            throw new InvalidOperationException(
                "Another change to this picklist was saved while the default items were being added. Add them again.", ex);
        }

        return new(missing);
    }
}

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
        catch (DbUpdateException)
        {
            // Someone else added them at the same moment, and the unique index refused these: the list has them. Any other failure surfaces.
            if ((await MissingPicklistDefaults.FindAsync(db, jurisdictionId, agencyId, type, cancellationToken)).Count > 0)
                throw;
            return new([]);
        }

        return new(missing);
    }
}

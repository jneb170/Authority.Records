using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Locations.Commands.SaveLocation;

public sealed class SaveLocationHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext) : IRequestHandler<SaveLocationCommand>
{
    public async Task Handle(SaveLocationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var location = await dbContext.Locations
            .Include(l => l.PlaceNames)
            .FirstOrDefaultAsync(l => l.Id == request.LocationId && l.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Location record not found.");

        var content = await LocationContents.OfAsync(dbContext, jurisdictionId, request, cancellationToken);
        var addressChanges = location.ChangesAddress(content);
        var pointChanges = !GeoCoordinates.Same(location.Coordinates, content.Coordinates);

        // The lock and the version first, so a caller who does not hold the location is told that and nothing else.
        location.Save(content, modificationContext, request.ExpectedVersion);

        // What the agency asks for is asked of a save that says where the location is, not of one that adds a name or a comment to a
        // location recorded before the agency asked (Documents/rulings/1.12.md). New coordinates are asked to be coordinates.
        if (addressChanges || pointChanges)
            await LocationContents.EnsureRequiredFieldsAsync(
                dbContext, tenantProvider.GetAgencyId(), content, coordinatesOnly: !addressChanges, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

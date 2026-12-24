using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Commands.UpdateLocationDetails;

public sealed class UpdateLocationDetailsHandler : IRequestHandler<UpdateLocationDetailsCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IModificationContext _modificationContext;

    public UpdateLocationDetailsHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        ICurrentUserContext currentUser,
        IModificationContext modificationContext)
    {
        _dbContext           = dbContext;
        _tenantProvider      = tenantProvider;
        _currentUser         = currentUser;
        _modificationContext = modificationContext;
    }

    public async Task Handle(UpdateLocationDetailsCommand request, CancellationToken cancellationToken)
    {
        var location = await _dbContext.Locations
            .Include(l => l.PlaceNames)
            .FirstOrDefaultAsync(l =>
                l.Id == request.LocationId &&
                l.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Location record not found.");

        // What this user was not shown of the location's words, because it names a protected person, is kept (roadmap 1.12). The form shows
        // one name, the first that is not hidden, and that is the one it replaces.
        var kept = (await ScreenPseudonyms.ForPlacesAsync(_dbContext, _currentUser, [location], cancellationToken)).SaveOf(location);

        location.UpdateDetails(
            request.StreetAddress,
            request.City,
            request.StreetNumber,
            request.PreDirectionId,
            request.StreetTypeId,
            request.PostDirectionId,
            request.StateId,
            request.CountryId,
            request.Zip,
            request.AptSuite,
            kept.Coordinates(request.Coordinates),
            request.CommonPlaceName,
            kept.Comments(request.Comments),
            kept.Address(request.Address),
            _modificationContext,
            // 1.25 PR 5: a save made against an older version is refused, once the lock has been checked.
            kept.Version(request.ExpectedVersion),
            kept.NamesWithFirst(request.CommonPlaceName));
        kept.EnsureNoneRefused();

        await LocationMatchKeyBuilder.SetAsync(_dbContext, location, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

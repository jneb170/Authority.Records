using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Queries.SearchLocations;

public sealed class SearchLocationsHandler
    : IRequestHandler<SearchLocationsQuery, IReadOnlyList<LocationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public SearchLocationsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task<IReadOnlyList<LocationDto>> Handle(
        SearchLocationsQuery request,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.LocationReadModels
            .AsNoTracking()
            .Where(l => l.JurisdictionId == _tenantProvider.GetJurisdictionId());

        var screen = string.IsNullOrWhiteSpace(request.AddressContains) && string.IsNullOrWhiteSpace(request.CommonPlaceName)
            ? PlaceNameScreen.NoPlaceName
            : await ScreenPseudonyms.ForPlaceNameSearchAsync(_dbContext, _currentUser, cancellationToken);

        // The text filters are the Locations list's.
        if (!string.IsNullOrWhiteSpace(request.AddressContains))
            query = query.Where(LocationFilters.Address(_dbContext, request.AddressContains, screen));

        if (!string.IsNullOrWhiteSpace(request.City))
        {
            var city = request.City.Trim().ToLower();
            query = query.Where(l => l.City.ToLower().Contains(city));
        }

        if (request.StateId.HasValue)
            query = query.Where(l => l.StateId == request.StateId);

        if (!string.IsNullOrWhiteSpace(request.Zip))
        {
            var zip = request.Zip.Trim();
            query = query.Where(l => l.Zip != null && l.Zip.StartsWith(zip));
        }

        if (!string.IsNullOrWhiteSpace(request.CommonPlaceName))
            query = query.Where(LocationFilters.FirstName(request.CommonPlaceName, screen));

        var results = await query
            .OrderBy(l => l.City)
            .ThenBy(l => l.StreetAddress)
            .Take(100)
            .ToListAsync(cancellationToken);

        var items = await LocationAddressFormatter.ToDtosAsync(
            _dbContext, _currentUser, _tenantProvider.GetJurisdictionId(), results, cancellationToken, screen.People);
        screen.Shown(results.Select(l => l.Id));
        return items;
    }
}

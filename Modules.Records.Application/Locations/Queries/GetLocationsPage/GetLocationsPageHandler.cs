using System.Linq.Expressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationsPage;

public sealed class GetLocationsPageHandler : IRequestHandler<GetLocationsPageQuery, PagedResult<LocationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetLocationsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task<PagedResult<LocationDto>> Handle(GetLocationsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.LocationReadModels
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId);

        // "1210 to 1250 Main" is about those numbers on that street, so its text is no place's name.
        var inRange = request.StreetNumberFrom is not null || request.StreetNumberTo is not null;
        var asksForName = !string.IsNullOrWhiteSpace(request.CommonPlaceName) || !string.IsNullOrWhiteSpace(request.PlaceName)
            || (!string.IsNullOrWhiteSpace(request.AddressContains) && !inRange)
            // Where a place stands among the others would tell its name's first letters.
            || request.SortField == LocationListSortFields.CommonPlace;
        var screen = asksForName
            ? await ScreenPseudonyms.ForPlaceNameSearchAsync(_dbContext, _currentUser, cancellationToken)
            : PlaceNameScreen.NoPlaceName;

        if (request.StreetNumberFrom is { } from)
            query = query.Where(l => l.StreetNumberValue >= from);
        if (request.StreetNumberTo is { } to)
            query = query.Where(l => l.StreetNumberValue <= to);
        if (!string.IsNullOrWhiteSpace(request.AddressContains))
            query = query.Where(inRange
                ? LocationFilters.OnStreet(request.AddressContains)
                : LocationFilters.Address(_dbContext, request.AddressContains, screen));
        if (!string.IsNullOrWhiteSpace(request.CrossStreetContains))
            query = query.Where(LocationFilters.Crossing(request.CrossStreetContains));
        if (request.Kind is not null)
            query = query.Where(l => l.Kind == request.Kind);
        if (request is { NearLatitude: { } latitude, NearLongitude: { } longitude, RadiusMeters: { } radius })
            query = query.Where(LocationFilters.Within(latitude, longitude, radius));
        if (request is { AreaLayerId: { } layerId, AreaCode: { } typedCode })
        {
            // The caller's own agency's layers only: another's beats are not theirs to look up locations by, though the index is shared.
            var agencyId = _tenantProvider.GetAgencyId();
            var code = typedCode.Trim().ToLowerInvariant();
            var inArea = _dbContext.LocationAreaAssignments
                .Where(a => a.AgencyId == agencyId && a.LayerId == layerId && a.AreaCode != null && a.AreaCode.ToLower() == code)
                .Select(a => a.LocationId);
            query = query.Where(l => inArea.Contains(l.Id));
        }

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

        if (!string.IsNullOrWhiteSpace(request.PlaceName))
            query = query.Where(LocationFilters.AnyName(_dbContext, request.PlaceName, screen));

        var (rows, totalCount, page) = await Sort(query, request, screen.Order(_dbContext))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        // Fill StreetLine (street type and directions) the same way as the other location queries (#135).
        var items = await LocationAddressFormatter.ToDtosAsync(_dbContext, _currentUser, jurisdictionId, rows, cancellationToken, screen.People);
        screen.Shown(rows.Select(l => l.Id));
        return new PagedResult<LocationDto>(items, totalCount, page, request.PageSize);
    }

    private static IOrderedQueryable<LocationReadModel> Sort(
        IQueryable<LocationReadModel> query, GetLocationsPageQuery request, Expression<Func<LocationReadModel, string?>>? placeName)
    {
        var descending = request.SortDescending;
        // The validator asks for the point with this sort.
        var distance = LocationFilters.SquaredDistance(request.NearLatitude ?? 0, request.NearLongitude ?? 0);
        IOrderedQueryable<LocationReadModel> ordered = (request.SortField, descending) switch
        {
            (LocationListSortFields.Distance,    false) => query.OrderBy(distance),
            (LocationListSortFields.Distance,    true)  => query.OrderByDescending(distance),
            (LocationListSortFields.Address,     false) => query.OrderBy(l => l.StreetAddress).ThenBy(l => l.StreetNumber),
            (LocationListSortFields.Address,     true)  => query.OrderByDescending(l => l.StreetAddress).ThenByDescending(l => l.StreetNumber),
            (LocationListSortFields.City,        false) => query.OrderBy(l => l.City),
            (LocationListSortFields.City,        true)  => query.OrderByDescending(l => l.City),
            (LocationListSortFields.Zip,         false) => query.OrderBy(l => l.Zip),
            (LocationListSortFields.Zip,         true)  => query.OrderByDescending(l => l.Zip),
            (LocationListSortFields.CommonPlace, false) when placeName is not null => query.OrderBy(placeName),
            (LocationListSortFields.CommonPlace, true)  when placeName is not null => query.OrderByDescending(placeName),
            (_,                                  false) => query.OrderBy(l => l.RecordNumber),
            _                                           => query.OrderByDescending(l => l.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(l => l.RecordNumber).ThenBy(l => l.Id)
            : ordered.ThenBy(l => l.RecordNumber).ThenBy(l => l.Id);
    }
}

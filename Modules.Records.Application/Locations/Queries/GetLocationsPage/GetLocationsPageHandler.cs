using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationsPage;

public sealed class GetLocationsPageHandler : IRequestHandler<GetLocationsPageQuery, PagedResult<LocationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetLocationsPageHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<PagedResult<LocationDto>> Handle(GetLocationsPageQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.LocationReadModels
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId);

        if (!string.IsNullOrWhiteSpace(request.AddressContains))
        {
            var term = request.AddressContains.Trim().ToLower();
            query = query.Where(l =>
                l.StreetAddress.ToLower().Contains(term) ||
                (l.StreetNumber != null && (l.StreetNumber + " " + l.StreetAddress).ToLower().Contains(term)) ||
                (l.CommonPlaceName != null && l.CommonPlaceName.ToLower().Contains(term)));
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
        {
            var place = request.CommonPlaceName.Trim().ToLower();
            query = query.Where(l => l.CommonPlaceName != null && l.CommonPlaceName.ToLower().Contains(place));
        }

        var (rows, totalCount, page) = await Sort(query, request.SortField, request.SortDescending)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        // Fill StreetLine (street type and directions) the same way as the other location queries (#135).
        var items = await LocationAddressFormatter.ToDtosAsync(_dbContext, jurisdictionId, rows, cancellationToken);
        return new PagedResult<LocationDto>(items, totalCount, page, request.PageSize);
    }

    private static IOrderedQueryable<LocationReadModel> Sort(IQueryable<LocationReadModel> query, string field, bool descending)
    {
        IOrderedQueryable<LocationReadModel> ordered = (field, descending) switch
        {
            (LocationListSortFields.Address,     false) => query.OrderBy(l => l.StreetAddress).ThenBy(l => l.StreetNumber),
            (LocationListSortFields.Address,     true)  => query.OrderByDescending(l => l.StreetAddress).ThenByDescending(l => l.StreetNumber),
            (LocationListSortFields.City,        false) => query.OrderBy(l => l.City),
            (LocationListSortFields.City,        true)  => query.OrderByDescending(l => l.City),
            (LocationListSortFields.Zip,         false) => query.OrderBy(l => l.Zip),
            (LocationListSortFields.Zip,         true)  => query.OrderByDescending(l => l.Zip),
            (LocationListSortFields.CommonPlace, false) => query.OrderBy(l => l.CommonPlaceName),
            (LocationListSortFields.CommonPlace, true)  => query.OrderByDescending(l => l.CommonPlaceName),
            (_,                                  false) => query.OrderBy(l => l.RecordNumber),
            _                                           => query.OrderByDescending(l => l.RecordNumber),
        };

        return descending
            ? ordered.ThenByDescending(l => l.RecordNumber).ThenBy(l => l.Id)
            : ordered.ThenBy(l => l.RecordNumber).ThenBy(l => l.Id);
    }
}

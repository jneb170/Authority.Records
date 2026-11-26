using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

public sealed class CountMapMarkersHandler
    : IRequestHandler<CountMapMarkersQuery, int>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public CountMapMarkersHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyTimeZoneProvider? timeZones = null)
    {
        _timeZones = timeZones;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<int> Handle(
        CountMapMarkersQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = request.JurisdictionId;
        var since          = request.Since;
        var agencyId       = _tenantProvider.GetAgencyId();

        // #134: rows the startup backfill has not reached yet are read in the agency's zone, as the backfill reads them.
        var fallbackZone = _timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null);
        DateTime? sinceLocal = since is { } start ? AgencyLocalTime.FromUtc(start, fallbackZone).Local : null;

        // Collect location IDs that have parseable coordinates for the jurisdiction.
        // This mirrors the approach in GetMapMarkersHandler so both queries agree on
        // which markers are valid, without pulling full coordinate strings or record data.
        var validLocationIds = await _dbContext.LocationReadModels
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId
                     && l.Coordinates != null && l.Coordinates != string.Empty)
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);

        if (validLocationIds.Count == 0)
            return 0;

        var incidentCount = await _dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(r => r.JurisdictionId == jurisdictionId
                     && !r.IsDeleted
                     && r.LocationId != null
                     && validLocationIds.Contains(r.LocationId.Value)
                     && (since == null
                         || (r.OccurredOn != null ? r.OccurredOn >= since : r.CreatedAtUtc >= since)))
            .CountAsync(cancellationToken);

        var arrestCount = await _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(r => r.JurisdictionId == jurisdictionId
                     && r.LocationId != null
                     && validLocationIds.Contains(r.LocationId.Value)
                     // #134: compared as UTC instants. A row the startup backfill has not reached yet has no instant
                     // and is compared by its wall-clock time with the window's start in the agency's zone.
                     && (since == null || (r.ArrestedAtUtc != null ? r.ArrestedAtUtc >= since : r.ArrestedAt >= sinceLocal)))
            .CountAsync(cancellationToken);

        var citationCount = await _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(r => r.JurisdictionId == jurisdictionId
                     && r.LocationId != null
                     && validLocationIds.Contains(r.LocationId.Value)
                     && (since == null || (r.IssuedAtUtc != null ? r.IssuedAtUtc >= since : r.IssueDate >= sinceLocal)))
            .CountAsync(cancellationToken);

        return incidentCount + arrestCount + citationCount;
    }
}

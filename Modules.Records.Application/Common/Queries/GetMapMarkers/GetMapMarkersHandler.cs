using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

public sealed class GetMapMarkersHandler
    : IRequestHandler<GetMapMarkersQuery, IReadOnlyList<MapMarkerDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public GetMapMarkersHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyTimeZoneProvider? timeZones = null)
    {
        _timeZones = timeZones;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<MapMarkerDto>> Handle(
        GetMapMarkersQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = request.JurisdictionId;
        var since          = request.Since;
        var agencyId       = _tenantProvider.GetAgencyId();

        // #134: rows the startup backfill has not reached yet are read in the agency's zone, as the backfill reads them.
        var fallbackZone = _timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null);
        DateTime? sinceLocal = since is { } start ? AgencyLocalTime.FromUtc(start, fallbackZone).Local : null;

        // Load location coordinates indexed by LocationId for fast lookup
        var locationCoords = await _dbContext.LocationReadModels
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId
                     && l.Coordinates != null && l.Coordinates != string.Empty)
            .Select(l => new { l.Id, l.Coordinates })
            .ToDictionaryAsync(l => l.Id, l => l.Coordinates, cancellationToken);

        var markers = new List<MapMarkerDto>();

        // Incidents — filter by OccurredOn; fall back to CreatedAtUtc when OccurredOn is null
        var incidents = await _dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(r => r.JurisdictionId == jurisdictionId
                     && !r.IsDeleted
                     && r.LocationId != null
                     && (since == null
                         || (r.OccurredOn != null ? r.OccurredOn >= since : r.CreatedAtUtc >= since)))
            .ToListAsync(cancellationToken);

        foreach (var r in incidents)
        {
            if (r.LocationId is null) continue;
            if (!locationCoords.TryGetValue(r.LocationId.Value, out var coords)) continue;
            if (!TryParseCoords(coords, out var lat, out var lng)) continue;

            var label = string.IsNullOrWhiteSpace(r.IncidentNum) ? $"#{r.RecordNumber}" : r.IncidentNum;
            var refDate = r.OccurredOn ?? r.CreatedAtUtc;
            markers.Add(new MapMarkerDto(
                "Incident", r.Id, r.RecordNumber, label,
                $"/incidents/{r.RecordNumber}",
                lat, lng, refDate));
        }

        // Arrests — filter by the arrest's instant
        var arrests = await _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(r => r.JurisdictionId == jurisdictionId
                     && r.LocationId != null
                     // #134: compared as UTC instants. A row the startup backfill has not reached yet has no instant
                     // and is compared by its wall-clock time with the window's start in the agency's zone.
                     && (since == null || (r.ArrestedAtUtc != null ? r.ArrestedAtUtc >= since : r.ArrestedAt >= sinceLocal)))
            .ToListAsync(cancellationToken);

        foreach (var r in arrests)
        {
            if (r.LocationId is null) continue;
            if (!locationCoords.TryGetValue(r.LocationId.Value, out var coords)) continue;
            if (!TryParseCoords(coords, out var lat, out var lng)) continue;

            var label = string.IsNullOrWhiteSpace(r.ArrestNum) ? $"#{r.RecordNumber}" : r.ArrestNum;
            markers.Add(new MapMarkerDto(
                "Arrest", r.Id, r.RecordNumber, label,
                $"/arrests/{r.RecordNumber}",
                lat, lng, RecordTimes.Instant(r.ArrestedAtUtc, r.ArrestedAt, fallbackZone)));
        }

        // Citations — filter by the issue instant
        var citations = await _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(r => r.JurisdictionId == jurisdictionId
                     && r.LocationId != null
                     && (since == null || (r.IssuedAtUtc != null ? r.IssuedAtUtc >= since : r.IssueDate >= sinceLocal)))
            .ToListAsync(cancellationToken);

        foreach (var r in citations)
        {
            if (r.LocationId is null) continue;
            if (!locationCoords.TryGetValue(r.LocationId.Value, out var coords)) continue;
            if (!TryParseCoords(coords, out var lat, out var lng)) continue;

            var label = string.IsNullOrWhiteSpace(r.CitationNum) ? $"#{r.RecordNumber}" : r.CitationNum;
            markers.Add(new MapMarkerDto(
                "Citation", r.Id, r.RecordNumber, label,
                $"/citations/{r.RecordNumber}",
                lat, lng, RecordTimes.Instant(r.IssuedAtUtc, r.IssueDate, fallbackZone)));
        }

        return markers;
    }

    private static bool TryParseCoords(string? coords, out double lat, out double lng)
    {
        lat = 0; lng = 0;
        if (string.IsNullOrWhiteSpace(coords)) return false;

        var parts = coords.Split(',', 2);
        if (parts.Length != 2) return false;

        return double.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out lat)
            && double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out lng);
    }
}

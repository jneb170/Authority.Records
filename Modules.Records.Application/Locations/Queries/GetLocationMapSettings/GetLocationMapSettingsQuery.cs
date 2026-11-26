using Modules.Records.Application.Abstractions.Audit;
using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Locations.Queries.GetLocationMapSettings;

/// <summary>
/// What a location map needs: the jurisdiction's Google Maps browser key and where the map starts for the caller's
/// agency, as the location pages and the location search read them. Those are open to users who may read locations,
/// so the query asks <see cref="Permissions.LocationRead"/>, not the settings permission every role holds.
/// </summary>
/// <remarks>
/// The home page's activity map is another screen: Blazor shows it to every signed-in user, starting at its own
/// default (39.5, -98.35). Its React screen gets its own answer when it is built; this one is the location pages'.
/// </remarks>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetLocationMapSettingsQuery : IRequest<LocationMapSettingsDto>;

/// <param name="MapsApiKey">The jurisdiction's Google Maps browser key; null when none is set, and the map is not shown.</param>
/// <param name="StartLatitude">Where the map is centered first: the agency's <c>MapStartCoordinates</c>, else the center of the United States.</param>
/// <param name="StartLongitude">The longitude of that point.</param>
public sealed record LocationMapSettingsDto(string? MapsApiKey, double StartLatitude, double StartLongitude)
{
    /// <summary>The geographic center of the contiguous United States, where a map starts when the agency set none.</summary>
    public const double DefaultLatitude = 39.8283;

    /// <inheritdoc cref="DefaultLatitude"/>
    public const double DefaultLongitude = -98.5795;
}

public sealed class GetLocationMapSettingsHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IJurisdictionConfigurationRepository jurisdictionConfiguration)
    : IRequestHandler<GetLocationMapSettingsQuery, LocationMapSettingsDto>
{
    public async Task<LocationMapSettingsDto> Handle(GetLocationMapSettingsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var key = jurisdictionId == Guid.Empty
            ? null
            : (await jurisdictionConfiguration.GetByJurisdictionIdAsync(jurisdictionId, cancellationToken))?.GoogleMapsApiKey;

        var agencyId = tenantProvider.GetAgencyId();
        var start = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.MapStartCoordinates)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);
        var (latitude, longitude) = ParseStart(start);

        return new LocationMapSettingsDto(string.IsNullOrWhiteSpace(key) ? null : key, latitude, longitude);
    }

    /// <summary>
    /// "latitude,longitude" in decimal degrees, as the location pages read it; anything else is the default. A value
    /// off the globe (latitude beyond ±90, longitude beyond ±180, as when the two are swapped) is the default too,
    /// where the pages pass it to the map as it is.
    /// </summary>
    internal static (double Latitude, double Longitude) ParseStart(string? value)
    {
        var parts = value?.Split(',');
        return parts is { Length: 2 }
            && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lng)
            && lat is >= -90 and <= 90 && lng is >= -180 and <= 180
            ? (lat, lng)
            : (LocationMapSettingsDto.DefaultLatitude, LocationMapSettingsDto.DefaultLongitude);
    }
}

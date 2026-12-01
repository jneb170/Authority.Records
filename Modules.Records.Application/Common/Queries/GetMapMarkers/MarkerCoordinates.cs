using System.Globalization;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

/// <summary>
/// Reads a location's stored coordinates ("latitude, longitude"). The one thing the classic home map
/// (<see cref="GetMapMarkersQuery"/>) and the analytics map (roadmap 1.21, D21) share.
/// </summary>
public static class MarkerCoordinates
{
    public static bool TryParse(string? coordinates, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;
        if (string.IsNullOrWhiteSpace(coordinates))
            return false;

        var parts = coordinates.Split(',', 2);
        if (parts.Length != 2)
            return false;

        return double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)
            && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out longitude);
    }
}

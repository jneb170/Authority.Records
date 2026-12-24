using System.Globalization;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

/// <summary>
/// Reads the "latitude, longitude" text of the agency's map starting point (<c>MapStartCoordinates</c>), for the hot spots (roadmap 1.21).
/// A location's point is its numbers, which the maps read as they are (roadmap 1.12, D25).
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

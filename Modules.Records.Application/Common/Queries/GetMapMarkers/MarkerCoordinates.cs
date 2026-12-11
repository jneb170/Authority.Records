using System.Globalization;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

/// <summary>
/// Reads a location's stored coordinates ("latitude, longitude"), for the analytics map and hot spots (roadmap 1.21, D21).
/// It stays where the classic home map's query was (removed in classic retirement A1), so its users keep their imports.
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

using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Reads the coordinate text a location carries ("33.0198, -96.6989"; roadmap 1.12). It decides whether a location that
/// rests on its coordinates (<see cref="LocationKinds.CoordinatesOnly"/>, a place with no city) has any: a pair that is
/// not two numbers, or not a point on the earth, is no coordinates at all.
/// </summary>
public static class GeoCoordinates
{
    public static bool TryRead(string? text, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split(',', 2);
        if (parts.Length != 2
            || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lng))
            return false;

        // "NaN" and "Infinity" parse, and NaN passes a plain range check, so the numbers must be finite first.
        if (!double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180)
            return false;

        latitude = lat;
        longitude = lng;
        return true;
    }

    /// <summary>
    /// Whether two coordinate texts say the same thing: the same point however it is written ("33.02,-96.7" and
    /// "33.020, -96.700"), or, where either cannot be read, the same text.
    /// </summary>
    public static bool Same(string? first, string? second)
    {
        if (TryRead(first, out var firstLat, out var firstLng) && TryRead(second, out var secondLat, out var secondLng))
            return firstLat.Equals(secondLat) && firstLng.Equals(secondLng);
        return string.Equals(first?.Trim() ?? string.Empty, second?.Trim() ?? string.Empty, StringComparison.Ordinal);
    }
}

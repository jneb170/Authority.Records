using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Reads <see cref="ConfigurationKeys.MapStartCoordinates"/>: "latitude,longitude" in decimal degrees, as the map
/// pages read it, falling back to <see cref="ConfigurationKeys.DefaultMapStartCoordinates"/>.
/// </summary>
public static class MapCoordinates
{
    /// <summary>Two decimal numbers separated by one comma, as the map pages accept them (any range).</summary>
    public static bool TryParse(string? value, out double latitude, out double longitude)
    {
        latitude = longitude = 0;
        var parts = value?.Split(',');
        return parts is { Length: 2 }
            && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)
            && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out longitude);
    }

    /// <summary>Parses and checks the range: latitude -90 to 90, longitude -180 to 180.</summary>
    public static bool IsValid(string? value) =>
        TryParse(value, out var lat, out var lng) && lat is >= -90 and <= 90 && lng is >= -180 and <= 180;

    /// <summary>
    /// The stored form: both numbers written with the invariant culture, no spaces ("39.82830, -98.5795" as
    /// "39.8283,-98.5795"), so the settings view compares a value with the default. Anything else is only trimmed.
    /// </summary>
    public static string Canonical(string value) =>
        TryParse(value, out var lat, out var lng)
            ? string.Create(CultureInfo.InvariantCulture, $"{lat},{lng}")
            : value.Trim();

    /// <summary>The configured point when it parses, otherwise the default.</summary>
    public static (double Latitude, double Longitude) FromConfigValue(string? value)
    {
        if (TryParse(value, out var lat, out var lng))
            return (lat, lng);
        TryParse(ConfigurationKeys.DefaultMapStartCoordinates, out lat, out lng);
        return (lat, lng);
    }
}

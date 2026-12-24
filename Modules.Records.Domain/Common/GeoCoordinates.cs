using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The one reader and writer of a location's point (roadmap 1.12, D4, D10, D11): two numbers in decimal degrees, latitude first,
/// to six decimals (about 11 cm), and the text "33.0198,-96.6989" that is kept in step with them until the text goes (PR 10).
/// </summary>
public static class GeoCoordinates
{
    /// <summary>The decimals a point is kept to.</summary>
    public const int Decimals = 6;

    /// <summary>
    /// The text is two numbers that lie on the earth, whatever they point at: what tells an address's coordinates from its words.
    /// What a location's point may be is <see cref="TryReadPoint"/>.
    /// </summary>
    public static bool TryRead(string? text, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split(',', 2);
        if (parts.Length != 2
            || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lng)
            || !IsOnEarth(lat, lng))
            return false;

        latitude = lat;
        longitude = lng;
        return true;
    }

    /// <summary>
    /// Reads a location's point from text a person typed, rounded as it is stored. Beyond <see cref="TryRead"/> it refuses what is
    /// not a point (<see cref="IsPoint"/>) and a pair that looks swapped (<see cref="LooksSwapped"/>): nothing here is guessed.
    /// </summary>
    public static bool TryReadPoint(string? text, out double latitude, out double longitude)
    {
        if (TryRead(text, out latitude, out longitude) && IsPoint(latitude, longitude) && !LooksSwapped(latitude, longitude))
        {
            (latitude, longitude) = (Round(latitude), Round(longitude));
            return true;
        }
        latitude = longitude = 0;
        return false;
    }

    /// <summary>The numbers are a point a location can have: on the earth, and not (0, 0), which a GPS or a geocoder gives for "no fix".</summary>
    public static bool IsPoint(double latitude, double longitude) =>
        IsOnEarth(latitude, longitude) && (Round(latitude), Round(longitude)) != (0, 0);

    /// <summary>
    /// South of the equator and east of Greenwich, where no US state or territory lies and where a pair with the longitude first lands
    /// from anywhere east of 90° W: Atlanta's "-84.388,33.749" is a point in Antarctica. (West of 90° W a swapped pair is off the earth.)
    /// </summary>
    public static bool LooksSwapped(double latitude, double longitude) => latitude < 0 && longitude > 0;

    /// <summary>The number as it is stored. Never a negative zero, which would be written "-0".</summary>
    public static double Round(double degrees) => Math.Round(degrees, Decimals) + 0.0;

    /// <summary>The text kept beside the numbers, and the same for one point however it was typed: "33.0198,-96.6989".</summary>
    public static string Text(double latitude, double longitude) =>
        string.Create(CultureInfo.InvariantCulture, $"{Round(latitude):0.######},{Round(longitude):0.######}");

    /// <summary>The point of a text with all six decimals, "33.019800, -96.698900", as many a map and form writes it; null when it is no point.</summary>
    public static string? WithEveryDecimal(string? text) =>
        TryRead(text, out var latitude, out var longitude)
            ? string.Create(CultureInfo.InvariantCulture, $"{Round(latitude):F6}, {Round(longitude):F6}")
            : null;

    // "NaN" and "Infinity" parse, and NaN passes a plain range check, so the numbers must be finite first.
    private static bool IsOnEarth(double latitude, double longitude) =>
        double.IsFinite(latitude) && double.IsFinite(longitude) && Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180;
}

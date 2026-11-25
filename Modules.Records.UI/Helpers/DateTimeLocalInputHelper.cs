using System.Globalization;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Helpers;

public static class DateTimeLocalInputHelper
{
    private const string DateTimeLocalFormat = "yyyy-MM-ddTHH:mm";

    public static string Format(DateTime value) =>
        value.ToString(DateTimeLocalFormat, CultureInfo.InvariantCulture);

    /// <summary>Formats a stored UTC value for a datetime-local input, in the agency's time zone (issue #95).</summary>
    public static string FormatLocal(DateTime? utcValue, IAgencyClock clock) =>
        utcValue.HasValue
            ? clock.ToAgencyTime(utcValue.Value).ToString(DateTimeLocalFormat, CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>
    /// The forms a datetime-local value arrives in. The browser's own value has minutes only, but Blazor's change
    /// event sends it normalised with seconds ("2025-07-04T14:30:00"), and a browser with a step set may add
    /// fractions. Accepting only the minutes form dropped every typed time on the record pages silently.
    /// </summary>
    private static readonly string[] AcceptedFormats =
        [DateTimeLocalFormat, "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];

    /// <summary>Parses a datetime-local value, to the minute: record times are entered and shown to the minute.</summary>
    public static bool TryParse(string? value, out DateTime parsed)
    {
        if (!DateTime.TryParseExact(value, AcceptedFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            return false;

        parsed = parsed.AddTicks(-(parsed.Ticks % TimeSpan.TicksPerMinute));
        return true;
    }

    public static bool TryParseNullable(string? value, out DateTime? parsed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = null;
            return true;
        }

        if (TryParse(value, out var parsedValue))
        {
            parsed = parsedValue;
            return true;
        }

        parsed = null;
        return false;
    }

    /// <summary>
    /// Converts a value bound to a datetime-local input, entered in the agency's time zone, to UTC.
    /// Not <see cref="DateTime.ToUniversalTime"/>, which reads it in the server's zone (UTC in production).
    /// </summary>
    public static DateTime? ToUtc(DateTime? agencyLocal, IAgencyClock clock) =>
        agencyLocal.HasValue
            ? DateTime.SpecifyKind(clock.ToUtc(agencyLocal.Value), DateTimeKind.Utc)
            : null;
}

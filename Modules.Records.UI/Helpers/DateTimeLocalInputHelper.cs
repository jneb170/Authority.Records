using System.Globalization;
using Modules.Records.Domain.Common;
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

    /// <summary>
    /// Reads a time typed into a datetime-local input, in the agency's zone, into the UTC instant a command takes
    /// (#134), under the agency's AmbiguousLocalTime and NonexistentLocalTime settings (<see cref="IAgencyClock.ReadEntry"/>).
    /// For a screen whose command takes a UTC instant rather than the typed time (case activity and task completion;
    /// the incident screen does the same through <see cref="IAgencyClock.ReadEntry"/> directly), so the screen, not the
    /// server, must resolve a repeated or skipped hour before converting. Returns
    /// false with the message to show while the time needs an answer (<c>EnteredTimePrompt</c>).
    /// </summary>
    public static bool TryReadEntry(DateTime agencyLocal, AmbiguousTimeChoice? choice, IAgencyClock clock, out DateTime utc, out string? problem)
    {
        var read = clock.ReadEntry(agencyLocal, choice);
        if (!read.IsResolved)
        {
            utc = default;
            problem = read.Message;
            return false;
        }

        utc = DateTime.SpecifyKind(read.Time!.Value.Utc, DateTimeKind.Utc);
        problem = null;
        return true;
    }

    /// <summary>
    /// The zone label for a time typed into an entry field (#134): the abbreviation at the instant it will be saved
    /// as, once it can be read (so the user's answer for a repeated hour shows CDT or CST); until then the zone's
    /// label for that wall-clock time.
    /// </summary>
    public static string EntryZoneLabel(DateTime agencyLocal, AmbiguousTimeChoice? choice, IAgencyClock clock)
        => clock.ReadEntry(agencyLocal, choice) is { IsResolved: true } read
            ? AgencyTimeZone.Abbreviation(clock.TimeZone, read.Time!.Value.Utc)
            : clock.ZoneLabel(agencyLocal);
}

using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// How an agency handles an entered wall-clock time that is ambiguous or does not exist in its zone
/// (<see cref="ConfigurationKeys.AmbiguousLocalTime"/> and <see cref="ConfigurationKeys.NonexistentLocalTime"/>),
/// and the clock its prompts write the time on (<see cref="ConfigurationKeys.TimeDisplayFormat"/>).
/// </summary>
public sealed record LocalTimeEntryPolicy(string Ambiguous, string Nonexistent, string TimeDisplay = TimeDisplayFormats.Default)
{
    /// <summary>The recommended defaults: ask about an ambiguous time, refuse a nonexistent one, and use a 24-hour clock.</summary>
    public static readonly LocalTimeEntryPolicy Default = new(AmbiguousLocalTimeModes.Default, NonexistentLocalTimeModes.Default);

    /// <summary>The policy from the stored setting values; an unset or unknown value takes its default.</summary>
    public static LocalTimeEntryPolicy FromConfigValues(string? ambiguous, string? nonexistent, string? timeDisplay = null)
        => new(AmbiguousLocalTimeModes.Normalize(ambiguous), NonexistentLocalTimeModes.Normalize(nonexistent),
            TimeDisplayFormats.Normalize(timeDisplay));

    /// <summary>The pattern the prompts write a time of day with, from <see cref="TimeDisplay"/>.</summary>
    public string TimePattern => TimeDisplayFormats.TimePattern(TimeDisplay);
}

/// <summary>Why an entered time could not be read without the user's help.</summary>
public enum LocalTimeEntryProblem
{
    /// <summary>The time was read.</summary>
    None,

    /// <summary>The time happens twice and the agency asks which occurrence was meant.</summary>
    NeedsChoice,

    /// <summary>The time does not exist and the agency refuses it.</summary>
    Nonexistent,
}

/// <summary>
/// The result of reading an entered wall-clock time: the time, or the problem that stops it being read, with a
/// message for the user. For a nonexistent time, <see cref="Suggested"/> is the time after the gap.
/// </summary>
public readonly record struct LocalTimeEntryResult(
    AgencyLocalTime? Time,
    LocalTimeEntryProblem Problem,
    string? Message,
    AgencyLocalTime? Suggested = null)
{
    public bool IsResolved => Problem == LocalTimeEntryProblem.None && Time is not null;
}

/// <summary>One of the two instants a repeated fall-back time can mean, for a prompt.</summary>
/// <param name="Choice">The choice to send back with the time.</param>
/// <param name="Label">"01:30 CDT".</param>
/// <param name="Description">"the first 01:30, before the clocks went back".</param>
public sealed record AmbiguousTimeOption(AmbiguousTimeChoice Choice, string Label, string Description);

/// <summary>
/// Reads a wall-clock time a user entered into an <see cref="AgencyLocalTime"/> under the agency's
/// <see cref="LocalTimeEntryPolicy"/> (#134): an ambiguous time is read with the user's choice, or the agency's
/// assumption, or refused until the user chooses; a nonexistent time is moved forward past the gap, or refused with
/// the time after the gap suggested. The application validators refuse what this refuses, and the entry screens use
/// it to prompt before saving, so both apply the same rule.
/// </summary>
public static class LocalTimeEntry
{
    /// <summary>The error code a validator attaches to a time that needs the user's choice.</summary>
    public const string AmbiguousErrorCode = "time.ambiguous";

    /// <summary>The error code a validator attaches to a time that does not exist.</summary>
    public const string NonexistentErrorCode = "time.nonexistent";

    /// <param name="local">The wall-clock time as typed; its <see cref="DateTime.Kind"/> is ignored.</param>
    /// <param name="zone">The zone the screen showed the time in.</param>
    /// <param name="choice">The user's answer to an earlier prompt, if any. It is used only when the time is ambiguous.</param>
    /// <param name="policy">The agency's policy.</param>
    public static LocalTimeEntryResult Resolve(DateTime local, TimeZoneInfo zone, AmbiguousTimeChoice? choice, LocalTimeEntryPolicy policy)
    {
        var wallClock = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        if (AgencyLocalTime.IsNonexistent(wallClock, zone))
        {
            var shifted = AgencyLocalTime.FromLocal(wallClock, zone);
            if (policy.Nonexistent == NonexistentLocalTimeModes.ShiftForward)
                return new LocalTimeEntryResult(shifted, LocalTimeEntryProblem.None, null);

            var message = string.Format(
                CultureInfo.InvariantCulture,
                "{0} does not exist on {1}: the clocks went forward. Did you mean {2}?",
                wallClock.ToString(policy.TimePattern, CultureInfo.InvariantCulture),
                wallClock.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
                Label(shifted, zone, policy.TimePattern));
            return new LocalTimeEntryResult(null, LocalTimeEntryProblem.Nonexistent, message, shifted);
        }

        if (AgencyLocalTime.IsAmbiguous(wallClock, zone))
        {
            AmbiguousTimeChoice? taken = choice ?? policy.Ambiguous switch
            {
                AmbiguousLocalTimeModes.AssumeDaylight => AmbiguousTimeChoice.Daylight,
                AmbiguousLocalTimeModes.AssumeStandard => AmbiguousTimeChoice.Standard,
                _ => null,
            };

            if (taken is { } c)
                return new LocalTimeEntryResult(AgencyLocalTime.FromLocal(wallClock, zone, c), LocalTimeEntryProblem.None, null);

            var options = AmbiguousOptions(wallClock, zone, policy.TimePattern);
            var message = string.Format(
                CultureInfo.InvariantCulture,
                "{0} on {1} happened twice: the clocks went back. Choose {2} (the first) or {3} (the second).",
                wallClock.ToString(policy.TimePattern, CultureInfo.InvariantCulture),
                wallClock.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
                options[0].Label,
                options[1].Label);
            return new LocalTimeEntryResult(null, LocalTimeEntryProblem.NeedsChoice, message);
        }

        return new LocalTimeEntryResult(AgencyLocalTime.FromLocal(wallClock, zone), LocalTimeEntryProblem.None, null);
    }

    /// <summary>
    /// The two instants an ambiguous wall-clock time can mean, first (daylight) then second (standard). Empty when the
    /// time is not ambiguous in the zone.
    /// </summary>
    /// <param name="timePattern">How to write the time of day; a 24-hour clock ("HH:mm") when null.</param>
    public static IReadOnlyList<AmbiguousTimeOption> AmbiguousOptions(DateTime local, TimeZoneInfo zone, string? timePattern = null)
    {
        timePattern ??= TimeDisplayFormats.TimePattern(null);
        if (!AgencyLocalTime.IsAmbiguous(local, zone))
            return [];

        var first = AgencyLocalTime.FromLocal(local, zone, AmbiguousTimeChoice.Daylight);
        var second = AgencyLocalTime.FromLocal(local, zone, AmbiguousTimeChoice.Standard);
        var time = first.Local.ToString(timePattern, CultureInfo.InvariantCulture);
        return
        [
            new AmbiguousTimeOption(AmbiguousTimeChoice.Daylight, Label(first, zone, timePattern), $"the first {time}, before the clocks went back"),
            new AmbiguousTimeOption(AmbiguousTimeChoice.Standard, Label(second, zone, timePattern), $"the second {time}, after the clocks went back"),
        ];
    }

    /// <summary>"03:30 CDT": the wall-clock time and the zone's abbreviation at that instant.</summary>
    /// <param name="timePattern">How to write the time of day; a 24-hour clock ("HH:mm") when null.</param>
    public static string Label(AgencyLocalTime time, TimeZoneInfo zone, string? timePattern = null)
        => $"{time.Local.ToString(timePattern ?? TimeDisplayFormats.TimePattern(null), CultureInfo.InvariantCulture)} {AgencyTimeZone.Abbreviation(zone, time.Utc)}";
}

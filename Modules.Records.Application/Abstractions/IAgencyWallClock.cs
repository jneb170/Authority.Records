using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// "Now" for the active agency, and the reading of a time the user typed (#134). Record times are compared
/// with <see cref="UtcNow"/> as UTC instants; <see cref="Now"/> is the agency's wall-clock time, for a
/// calendar date such as today's.
/// </summary>
public interface IAgencyWallClock
{
    /// <summary>Now, in the active agency's zone (<see cref="DateTimeKind.Unspecified"/>).</summary>
    DateTime Now { get; }

    /// <summary>Now, as a UTC instant. Record times are compared with it as instants (#134 step 4).</summary>
    DateTime UtcNow { get; }

    /// <summary>Now and the active agency's zone, for an aggregate that dates something itself.</summary>
    AgencyCalendar Calendar => new(UtcNow, EntryZone(null));

    /// <summary>
    /// The zone a screen entered a time in (<paramref name="entryTimeZoneId"/>), or the active agency's zone when it
    /// names none or one this host does not know.
    /// </summary>
    TimeZoneInfo EntryZone(string? entryTimeZoneId);

    /// <summary>The active agency's policy for ambiguous and nonexistent entered times.</summary>
    LocalTimeEntryPolicy EntryPolicy { get; }

    /// <summary>
    /// Reads a wall-clock time the user typed, in the zone the screen showed (<see cref="EntryZone"/>), under the
    /// agency's <see cref="EntryPolicy"/>, with the user's answer to an earlier prompt (<paramref name="choice"/>).
    /// </summary>
    LocalTimeEntryResult ReadEntry(DateTime local, string? entryTimeZoneId, AmbiguousTimeChoice? choice);
}

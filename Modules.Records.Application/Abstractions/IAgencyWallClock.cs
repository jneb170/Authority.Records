namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The current wall-clock time in the active agency's time zone (<c>ConfigurationKeys.TimeZoneId</c>,
/// default Central). Use it wherever a value stored as agency wall-clock time, such as an
/// arrest's <c>ArrestedAt</c> or a citation's <c>IssueDate</c>, is compared with "now".
/// <see cref="DateTime.UtcNow"/> is 5 to 6 hours ahead of a US agency's wall clock (#134).
/// </summary>
public interface IAgencyWallClock
{
    /// <summary>Now, in the active agency's zone (<see cref="DateTimeKind.Unspecified"/>).</summary>
    DateTime Now { get; }

    /// <summary>
    /// Now, in the zone a screen entered a time in (<paramref name="entryTimeZoneId"/>), or in the active agency's
    /// zone when it names none or one this host does not know. A save handler reads a typed time in that zone
    /// (<c>EntryTimeZone.Resolve</c>), so its "not in the future" rule must compare in the same zone: a page left
    /// open across a change to the agency's zone would otherwise be judged against the new zone's clock (#134).
    /// </summary>
    DateTime NowIn(string? entryTimeZoneId);
}

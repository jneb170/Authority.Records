namespace Modules.Records.Domain.Abstractions;

/// <summary>
/// Resolves an agency's configured <see cref="Common.ConfigurationKeys.TimeZoneId"/> (default
/// Central). Rules that compare a wall-clock record time (an arrest's <c>ArrestedAt</c>, a
/// citation's <c>IssueDate</c>) with "now" need it, so both sides are agency wall-clock time.
/// </summary>
public interface IAgencyTimeZoneProvider
{
    /// <summary>The agency's zone, or the default zone when the agency has none set (or is <see cref="Guid.Empty"/>).</summary>
    TimeZoneInfo GetTimeZone(Guid agencyId);
}

using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// The checks the incident's validators make on its times (post-MVP item 2, "When it happened"), between UTC instants
/// (#134). The order itself is the domain's (<c>Incident.EnsureTimesInOrder</c>); "now" is the validators'.
/// </summary>
internal static class IncidentTimeRules
{
    public const string ReportedInFutureMessage = "Reported on can't be in the future.";

    /// <summary>Whether <paramref name="value"/> is after now.</summary>
    public static bool InFuture(DateTime value, TimeProvider clock) => Utc(value) > clock.GetUtcNow().UtcDateTime;

    /// <summary>Whether <paramref name="value"/> is at or after <paramref name="start"/>, to the minute, as the domain compares them.</summary>
    public static bool NotBefore(DateTime value, DateTime start) => Incident.Minute(value) >= Incident.Minute(start);

    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}

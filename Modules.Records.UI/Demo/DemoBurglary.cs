using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The times the burglary's story (<c>26-004512</c>) tells in more than one place, all counted from the arrest, so the custody record,
/// the warrant and the case's log agree whatever the hour the demo was seeded at.
/// </summary>
internal static class DemoBurglary
{
    /// <summary>How long before the seeding the pharmacy was broken into, and the arrest was made.</summary>
    internal static readonly TimeSpan OccurredAgo = new(6, 3, 0, 0), ArrestedAgo = new(2, 2, 0, 0);

    internal static readonly TimeZoneInfo Zone = AgencyTimeZone.FromConfigValue(null);

    /// <summary>The lab's match of the prints: the afternoon two days before the arrest.</summary>
    internal static DateTime LabMatchUtc(DateTime arrestedUtc) => At(arrestedUtc, -2, new TimeOnly(15, 10));

    /// <summary>The magistrate finds probable cause and signs the warrant: the afternoon before the arrest.</summary>
    internal static DateTime WarrantSignedUtc(DateTime arrestedUtc) => At(arrestedUtc, -1, new TimeOnly(14, 5));

    /// <summary>A magistrate sees him the morning after the arrest.</summary>
    internal static DateTime SeenByMagistrateUtc(DateTime arrestedUtc) => At(arrestedUtc, 1, new TimeOnly(9, 20));

    internal static DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, Zone));

    private static DateTime At(DateTime arrestedUtc, int days, TimeOnly time) =>
        TimeZoneInfo.ConvertTimeToUtc(LocalDate(DateTime.SpecifyKind(arrestedUtc, DateTimeKind.Utc)).AddDays(days).ToDateTime(time), Zone);
}

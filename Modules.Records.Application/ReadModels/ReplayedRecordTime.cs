using Modules.Records.Domain.Common;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// The #134 columns for a read model when a details-updated payload written before step 2 is replayed: it carries
/// the old time column but no zone, offset or instant. Leaving the new columns as they were would pair the replayed
/// time with the offset or instant of another, so they are recomputed from the replayed time in the zone the read
/// model already holds. That is a function of the payload and the stored zone only, so a second replay writes the
/// same values. A read model with no zone yet keeps its empty columns, which the startup backfill fills.
/// </summary>
internal static class ReplayedRecordTime
{
    /// <summary>The offset of an incident's <c>OccurredOn</c> (UTC) in the zone the read model holds.</summary>
    public static short? IncidentOffset(DateTime? occurredOnUtc, string? timeZoneId)
        => occurredOnUtc is { } occurred && RecordTimeZone.Resolve(timeZoneId, null) is { } zone
            ? AgencyLocalTime.FromUtc(occurred, zone).OffsetMinutes
            : null;

    /// <summary>An arrest or citation wall-clock time read in the zone the read model holds; null when it holds none.</summary>
    public static AgencyLocalTime? FromWallClock(DateTime local, string? timeZoneId)
        => RecordTimeZone.Resolve(timeZoneId, null) is { } zone ? AgencyLocalTime.FromLocal(local, zone) : null;
}

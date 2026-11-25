using Modules.Records.Domain.Common;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// The #134 columns for a read model when a details-updated payload written before step 2 is replayed: it carries
/// the old time column but no zone, offset or instant. Leaving the new columns as they were would pair the replayed
/// time with the offset or instant of another, so they are recomputed from the replayed time in the zone the read
/// model already holds. That is a function of the payload and the stored zone only, so a second replay writes the
/// same values. A read model with no zone yet keeps its empty columns, which the startup backfill fills.
/// </summary>
/// <remarks>
/// A stored zone this host does not know is not replaced by a fallback zone here, unlike
/// <see cref="RecordTimeZone.Resolve"/>: the read model keeps the stored zone id, and an offset or instant taken in
/// another zone would contradict it. The derived values are cleared instead (null), as the backfill leaves a row
/// whose zone it cannot find.
/// </remarks>
internal static class ReplayedRecordTime
{
    /// <summary>
    /// The offset of an incident's <c>OccurredOn</c> (UTC) in the zone the read model holds; null when it holds none
    /// or one this host does not know.
    /// </summary>
    public static short? IncidentOffset(DateTime? occurredOnUtc, string? timeZoneId)
        => occurredOnUtc is { } occurred && AgencyTimeZone.TryFind(timeZoneId, out var zone)
            ? AgencyLocalTime.FromUtc(occurred, zone).OffsetMinutes
            : null;

    /// <summary>
    /// An arrest or citation wall-clock time read in the zone the read model holds; null when that zone is unknown
    /// on this host. Call it only when the read model holds a zone (<see cref="HoldsZone"/>).
    /// </summary>
    public static AgencyLocalTime? FromWallClock(DateTime local, string? timeZoneId)
        => AgencyTimeZone.TryFind(timeZoneId, out var zone) ? AgencyLocalTime.FromLocal(local, zone) : null;

    /// <summary>Whether a read model has a zone yet; one with none is left for the backfill.</summary>
    public static bool HoldsZone(string? timeZoneId) => !string.IsNullOrWhiteSpace(timeZoneId);
}

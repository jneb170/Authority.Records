using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>What of a report says which areas it is in (roadmap 1.12, D19): where it happened, and on which day.</summary>
/// <param name="OwnerType">One of <see cref="RestrictableRecordTypes"/>.</param>
/// <param name="LocationId">Null for a report that names no location.</param>
/// <param name="EventDate">The day it happened by the report's own clock, as the report facts count it (1.21, D3).</param>
public sealed record StampedReport(string OwnerType, Guid OwnerId, Guid JurisdictionId, Guid AgencyId, Guid? LocationId, DateOnly EventDate);

/// <summary>
/// The area of one layer a report is in (roadmap 1.12, D19), by the boundaries that applied on the day it happened. It stays when the
/// boundaries change, so that a year's figures by beat can be printed again. It follows the report's own location and date, and a
/// correction of that location; the boundaries it was placed by change only when somebody asks for that (<see cref="AreaStampRun"/>).
/// </summary>
/// <remarks>
/// It says where the report happened, as the report's location does, so it is read only for a report the reader was found to see (D20).
/// </remarks>
public sealed class ReportAreaStamp
{
    /// <summary>One of <see cref="RestrictableRecordTypes"/>.</summary>
    public string OwnerType { get; private set; } = string.Empty;

    public Guid OwnerId { get; private set; }
    public Guid LayerId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The version of the layer it was placed by.</summary>
    public Guid VersionId { get; private set; }

    /// <summary>One of <see cref="AreaAssignmentMethods"/>.</summary>
    public string Method { get; private set; } = string.Empty;

    /// <summary>The report happened before the layer's first boundaries, and was placed by those: they are later than it is (D21).</summary>
    public bool Retro { get; private set; }

    /// <summary>The code of the version's area it is in; null when it is in none.</summary>
    public string? AreaCode { get; private set; }

    /// <summary>The area's name in that version.</summary>
    public string? AreaName { get; private set; }

    /// <summary>The report's location, and that location's content version, as it was placed by them.</summary>
    public Guid? LocationId { get; private set; }

    /// <inheritdoc cref="LocationId"/>
    public Guid? LocationVersion { get; private set; }

    /// <summary>The day the report happened, as it was placed by it.</summary>
    public DateOnly EventDate { get; private set; }

    public DateTime StampedAtUtc { get; private set; }

    private ReportAreaStamp() { } // EF

    public ReportAreaStamp(
        StampedReport report, AreaLayerVersion version, Guid? locationVersion, AreaPlacement placement, string? areaName, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(version);
        (OwnerType, OwnerId, LayerId, JurisdictionId, AgencyId) = (report.OwnerType, report.OwnerId, version.LayerId, report.JurisdictionId, report.AgencyId);
        Place(report, version, locationVersion, placement, areaName, nowUtc);
    }

    /// <summary>Places the report by a version of the same layer.</summary>
    public void Place(
        StampedReport report, AreaLayerVersion version, Guid? locationVersion, AreaPlacement placement, string? areaName, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(placement);
        if (version.LayerId != LayerId || version.AgencyId != AgencyId)
            throw new ArgumentException("The version is another layer's.", nameof(version));
        if ((report.OwnerType, report.OwnerId) != (OwnerType, OwnerId))
            throw new ArgumentException("The stamp is another report's.", nameof(report));

        (VersionId, Method, AreaCode, AreaName) = (version.Id, placement.Method, placement.AreaCode, placement.AreaCode is null ? null : areaName);
        (LocationId, LocationVersion, EventDate, StampedAtUtc) = (report.LocationId, locationVersion, report.EventDate, nowUtc);
        Retro = report.EventDate < version.EffectiveOn;
    }

    /// <summary>True when it says already what it would after being placed so.</summary>
    public bool Says(AreaLayerVersion version, AreaPlacement placement) =>
        (VersionId, Method, AreaCode) == (version.Id, placement.Method, placement.AreaCode);

    /// <summary>
    /// The version the report is to be placed by now, or null while its stamp stands (D19, D21). One not stamped yet, or whose location or
    /// day is another than it was stamped by, goes by the version for its day. One whose location was corrected is in the same place, better
    /// described, so it keeps its version. A change of boundaries is no reason.
    /// </summary>
    /// <param name="stamp">The report's in this layer, or null.</param>
    /// <param name="locationVersion">Its location's content version now.</param>
    /// <param name="versions">Every version of the layer.</param>
    public static AreaLayerVersion? Due(
        ReportAreaStamp? stamp, StampedReport report, Guid? locationVersion, IReadOnlyCollection<AreaLayerVersion> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (!IsDue(stamp, report, locationVersion))
            return null;
        return stamp is null || !stamp.IsWhereAndWhen(report)
            ? AreaLayerVersion.ForReportOn(versions, report.EventDate)
            : versions.First(v => v.Id == stamp.VersionId);
    }

    /// <summary>Whether <see cref="Due"/> names a version, which it takes no versions to tell.</summary>
    /// <inheritdoc cref="Due"/>
    public static bool IsDue(ReportAreaStamp? stamp, StampedReport report, Guid? locationVersion)
    {
        ArgumentNullException.ThrowIfNull(report);
        return stamp is null || !stamp.IsWhereAndWhen(report) || stamp.LocationVersion != locationVersion;
    }

    private bool IsWhereAndWhen(StampedReport report) => LocationId == report.LocationId && EventDate == report.EventDate;
}

/// <summary>
/// What a stamp said before a re-derive changed it (roadmap 1.12, D22): one for each change, so that a figure published before it can be
/// explained after it, however often the layer is re-derived. Read as the stamp is, only through its report.
/// </summary>
public sealed class ReportAreaStampHistory
{
    public Guid Id { get; private set; }

    /// <summary>The <see cref="AreaStampRun"/> that changed the stamp.</summary>
    public Guid RunId { get; private set; }

    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }
    public Guid LayerId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid VersionId { get; private set; }
    public string Method { get; private set; } = string.Empty;
    public bool Retro { get; private set; }
    public string? AreaCode { get; private set; }
    public string? AreaName { get; private set; }
    public Guid? LocationId { get; private set; }
    public DateOnly EventDate { get; private set; }

    /// <summary>When the stamp was placed as this row has it.</summary>
    public DateTime StampedAtUtc { get; private set; }

    public DateTime ReplacedAtUtc { get; private set; }

    private ReportAreaStampHistory() { } // EF

    /// <param name="stamp">As it is, before it is placed again.</param>
    public ReportAreaStampHistory(ReportAreaStamp stamp, Guid runId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        (Id, RunId, ReplacedAtUtc) = (Guid.NewGuid(), runId, nowUtc);
        (OwnerType, OwnerId, LayerId, JurisdictionId, AgencyId) = (stamp.OwnerType, stamp.OwnerId, stamp.LayerId, stamp.JurisdictionId, stamp.AgencyId);
        (VersionId, Method, Retro, AreaCode, AreaName) = (stamp.VersionId, stamp.Method, stamp.Retro, stamp.AreaCode, stamp.AreaName);
        (LocationId, EventDate, StampedAtUtc) = (stamp.LocationId, stamp.EventDate, stamp.StampedAtUtc);
    }
}

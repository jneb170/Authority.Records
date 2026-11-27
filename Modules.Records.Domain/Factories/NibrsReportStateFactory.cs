using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>
/// Creates the state of a report the state program accepted for the first time (roadmap 1.2, specification section 5).
/// A report with a row already (accepted before, or deleted at the state) records its next acceptance on that row,
/// since there is one row per source and report type.
/// </summary>
public sealed class NibrsReportStateFactory
{
    /// <inheritdoc cref="NibrsReportState.RecordAcceptance"/>
    public NibrsReportState Accept(
        Guid jurisdictionId,
        Guid agencyId,
        NibrsReportSourceKind sourceKind,
        Guid sourceId,
        long sourceRecordNumber,
        INibrsReport report,
        string expectedFingerprint,
        DateOnly acceptedOn,
        string? reference,
        DateOnly agencyToday,
        Guid userId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(report);
        var state = new NibrsReportState(jurisdictionId, agencyId, sourceKind, sourceId, sourceRecordNumber, report.ReportType);
        state.RecordAcceptance(report, expectedFingerprint, acceptedOn, reference, agencyToday, userId, nowUtc);
        return state;
    }
}

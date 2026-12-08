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

    /// <summary>The first row of a report a submission sent and the state accepted (roadmap 1.15, D14).</summary>
    /// <inheritdoc cref="NibrsReportState.RecordSentAcceptance"/>
    public NibrsReportState AcceptSent(
        Guid jurisdictionId,
        Guid agencyId,
        NibrsReportSourceKind sourceKind,
        Guid sourceId,
        long sourceRecordNumber,
        INibrsReport sent,
        DateOnly acceptedOn,
        string? reference,
        DateOnly agencyToday,
        Guid submissionId,
        Guid userId,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(sent);
        var state = new NibrsReportState(jurisdictionId, agencyId, sourceKind, sourceId, sourceRecordNumber, sent.ReportType);
        state.RecordSentAcceptance(sent, acceptedOn, reference, agencyToday, submissionId, userId, nowUtc);
        return state;
    }

    /// <summary>The first row of a report the state holds a copy of that the agency never recorded (roadmap 1.15, 056 and 759).</summary>
    /// <inheritdoc cref="NibrsReportState.RecordStateCopy"/>
    public NibrsReportState RecordStateCopy(
        Guid jurisdictionId,
        Guid agencyId,
        NibrsReportSourceKind sourceKind,
        Guid sourceId,
        long sourceRecordNumber,
        NibrsReportKeys sentKeys,
        DateOnly recordedOn,
        DateOnly agencyToday,
        Guid submissionId,
        Guid userId,
        DateTime nowUtc)
    {
        var state = new NibrsReportState(jurisdictionId, agencyId, sourceKind, sourceId, sourceRecordNumber, NibrsReportState.TypeOf(sourceKind));
        state.RecordStateCopy(sentKeys, recordedOn, agencyToday, submissionId, userId, nowUtc);
        return state;
    }
}

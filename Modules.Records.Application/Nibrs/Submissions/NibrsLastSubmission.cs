using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// The last submission that carried a record's report (roadmap 1.15, "Report status and the work queue"), as the record's
/// NIBRS view shows it: the month, the action, the outcome and the state's numbers with their messages. "Carried" is the
/// report's latest item written into a submission sent to the state (sent or closed), as the preparation reads the state's
/// latest word on it (<see cref="NibrsDueReports.LatestSentItemsAsync"/>): a withdrawn submission never reached the state, and
/// a held item was never written.
/// </summary>
/// <param name="Sequence">The agency's running number of the submission ("November 2026, submission 2").</param>
/// <param name="SentOn">The date the clerk recorded it sent (agency-local).</param>
/// <param name="Outcome">What the state did with the report; <see cref="NibrsSubmissionOutcome.Pending"/> while it has not said.</param>
/// <param name="RejectedAfterAcceptance">Rejected by an error the state passed on after accepting the report (D15): the state holds it.</param>
/// <param name="Results">
/// The state's errors and warnings on it that this reader may see, in the order the state returned them, reduced as the
/// submission's items are (<see cref="NibrsResultDetail"/>): about an arrestee only for a reader who may open every arrest and
/// citation behind the report, about property only for a reader of property.
/// </param>
/// <param name="ResultsWithheld">One neutral line for each kind of result withheld from this reader.</param>
public sealed record NibrsLastSubmissionDto(
    Guid SubmissionId,
    Guid ItemId,
    int ReportingYear,
    int ReportingMonth,
    int Sequence,
    DateOnly? SentOn,
    NibrsSubmissionAction Action,
    NibrsSubmissionOutcome Outcome,
    DateTime? OutcomeAtUtc,
    NibrsOutcomeSource? OutcomeSource,
    bool RejectedAfterAcceptance,
    IReadOnlyList<NibrsSubmissionResultDto> Results,
    IReadOnlyList<string> ResultsWithheld);

/// <summary>Finds and reduces <see cref="NibrsLastSubmissionDto"/> for one reader.</summary>
public static class NibrsLastSubmissions
{
    /// <summary>
    /// The last submission that carried the report kept under <paramref name="kind"/> and <paramref name="sourceId"/>, as this
    /// reader may see it; null when none did, or when the reader's view does not reach the item (<see
    /// cref="NibrsSubmissionQuerySupport.Visible"/>: the source's read permission, restrictions and read scope, and
    /// <c>nibrs.report</c>'s scope, as the submission's items list asks). The caller asks it only of a reader who holds
    /// <c>nibrs.report</c> at a scope that covers the source.
    /// </summary>
    public static async Task<NibrsLastSubmissionDto?> ForAsync(
        IApplicationDbContext db, Guid jurisdictionId, NibrsReportSourceKind kind, Guid sourceId, NibrsReportType reportType,
        CancellationToken cancellationToken)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        var sent = NibrsSubmissionQuerySupport.Submissions(db, jurisdictionId)
            .Where(s => s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed);
        var items = NibrsSubmissionQuerySupport.Visible(sent.SelectMany(s => s.Items), access)
            .Where(i => i.AgencyId == agencyId && !i.Held && i.SourceKind == kind && i.SourceId == sourceId && i.ReportType == reportType);
        // A report's items are few (one per submission that took it), so they are read whole and the latest picked here.
        var rows = await items
            .Select(i => new
            {
                i.SubmissionId, ItemId = i.Id, i.Action, i.Outcome, i.OutcomeAtUtc, i.OutcomeSource, i.RejectedAfterAcceptance,
                i.ContributingRecords,
            })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return null;
        var submissionIds = rows.Select(r => r.SubmissionId).Distinct().ToList();
        var submissions = await sent.Where(s => submissionIds.Contains(s.Id))
            .Select(s => new { s.Id, s.ReportingYear, s.ReportingMonth, s.Sequence, s.SentOn })
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        var latest = rows.Where(r => submissions.ContainsKey(r.SubmissionId))
            .OrderByDescending(r => submissions[r.SubmissionId].Sequence)
            .FirstOrDefault();
        if (latest is null)
            return null;
        var submission = submissions[latest.SubmissionId];

        var opensArrestees = (await NibrsSubmissionQuerySupport.OpensArresteesAsync(
            db, access, [(latest.ItemId, latest.ContributingRecords)], cancellationToken)).Contains(latest.ItemId);
        var results = await NibrsSubmissionQuerySupport.ResultsOfAsync(db, agencyId, [latest.ItemId], cancellationToken);
        var (shown, withheld) = NibrsResultDetail.Shown(results[latest.ItemId], opensArrestees, access.CanReadProperty);
        return new NibrsLastSubmissionDto(
            latest.SubmissionId, latest.ItemId, submission.ReportingYear, submission.ReportingMonth, submission.Sequence, submission.SentOn,
            latest.Action, latest.Outcome, latest.OutcomeAtUtc, latest.OutcomeSource, latest.RejectedAfterAcceptance, shown, withheld);
    }
}

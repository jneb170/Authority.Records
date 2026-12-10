using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// The NIBRS work queue's submission kinds (roadmap 1.15, "Report status and the work queue"): the reports sent to the state
/// that wait for its answer, or that it refused. They come from the submissions' items rather than the report states, so a
/// report the state never accepted is among them; <see cref="GetNibrsWorkQueueQuery"/> keeps the two report-state kinds
/// (changed since acceptance, deletion needed). A report never sent is not a row: the prepared submission lists it, with the
/// held ones and why. The zero report names no record and is on its submission's page only.
/// <para>
/// Every row is a submission's item the reader may see as the submission's items list shows them (the source's read
/// permission, restrictions and read scope, and <c>nibrs.report</c>'s scope; <see cref="NibrsSubmissionQuerySupport.Visible"/>),
/// listed and counted only then, with the state's results reduced as that list reduces them (<see cref="NibrsResultDetail"/>):
/// about an arrestee only for a reader who may open every arrest and citation the item was written from, about property only
/// for a reader of property, one neutral line for each kind withheld. Never an item's projection or its contributing records.
/// </para>
/// </summary>
/// <param name="Kind">Which of the three kinds to list; required.</param>
[ScopeCheckedInHandler("Lists only the submitted reports whose source record the user may read and their nibrs.report scope covers, as the submission's items are listed.")]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.List)]
public sealed record GetNibrsSubmittedQueueQuery(
    NibrsSubmittedQueueKind? Kind,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<NibrsSubmittedQueueItemDto>>;

/// <summary>The work queue's kinds read from the submissions (roadmap 1.15, "Report status and the work queue").</summary>
public enum NibrsSubmittedQueueKind
{
    /// <summary>Written into a submission recorded as sent, with no outcome yet (D16): wait for the state's answer.</summary>
    AwaitingResponse,

    /// <summary>
    /// The report's latest item at the state was rejected and the report is still the one sent (D3), so sending it again gets
    /// the same error: correct the record, or add it to the next preparation if the error was outside it. A rejection the
    /// clerk marked resolved (needing no change) stays here, outcome <c>Resolved</c>: the state still holds nothing of the
    /// report until it is added to a preparation, which lists it the same way.
    /// </summary>
    Rejected,

    /// <summary>
    /// Rejected by an error the state passed on after accepting the report (D15), its latest item at the state, the rejection
    /// not marked resolved: the state holds the report; correct the record so the next submission replaces it, or mark the
    /// rejection resolved.
    /// </summary>
    RejectedAfterAcceptance,
}

/// <summary>One report in the work queue's submission kinds: the item, as the submission's items list shows it, and its submission.</summary>
/// <param name="Sequence">The agency's running number of the submission ("November 2026, submission 2").</param>
/// <param name="SentOn">The date the clerk recorded the submission sent (agency-local).</param>
/// <param name="Item">The item, reduced for this reader as <see cref="GetNibrsSubmissionItemsQuery"/> reduces it.</param>
public sealed record NibrsSubmittedQueueItemDto(
    NibrsSubmittedQueueKind Kind,
    int ReportingYear,
    int ReportingMonth,
    int Sequence,
    DateOnly? SentOn,
    NibrsSubmissionItemDto Item) : IAuditSubject
{
    /// <summary>The source record, for the audit row of the queue that listed it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => Item.GetAuditSubject();
}

public sealed class GetNibrsSubmittedQueueValidator : AbstractValidator<GetNibrsSubmittedQueueQuery>
{
    public GetNibrsSubmittedQueueValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Kind).NotNull().WithMessage("Say which kind to list: AwaitingResponse, Rejected or RejectedAfterAcceptance.");
        RuleFor(x => x.Kind).IsInEnum();
    }
}

public sealed class GetNibrsSubmittedQueueHandler(IApplicationDbContext db, ITenantProvider tenant, ILogger<GetNibrsSubmittedQueueHandler> logger)
    : IRequestHandler<GetNibrsSubmittedQueueQuery, PagedResult<NibrsSubmittedQueueItemDto>>
{
    public async Task<PagedResult<NibrsSubmittedQueueItemDto>> Handle(GetNibrsSubmittedQueueQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;
        var kind = request.Kind!.Value;
        var submissions = NibrsSubmissionQuerySupport.Submissions(db, jurisdictionId);
        // Sent to the state: a closed submission's items all have their outcome; a withdrawn one never reached the state.
        var sent = submissions.Where(s => s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed);
        var items = NibrsSubmissionQuerySupport.Visible(sent.SelectMany(s => s.Items), access)
            .Where(i => !i.Held && i.SourceKind != null && i.SourceId != null);

        var (rows, total, page) = kind == NibrsSubmittedQueueKind.AwaitingResponse
            ? await AwaitingAsync(items, sent, request, cancellationToken)
            : await RejectedAsync(items, kind, jurisdictionId, access.AgencyId, request, cancellationToken);

        var opensArrestees = await NibrsSubmissionQuerySupport.OpensArresteesAsync(
            db, access, rows.Select(r => (r.Row.ItemId, r.Row.ContributingRecords)), cancellationToken);
        var results = await NibrsSubmissionQuerySupport.ResultsOfAsync(db, access.AgencyId, rows.Select(r => r.Row.ItemId).ToList(), cancellationToken);
        var shown = rows.Select(r =>
        {
            var opens = opensArrestees.Contains(r.Row.ItemId);
            var item = NibrsHeldDetail.Shown(r.Row, opens, access.CanReadProperty,
                NibrsResultDetail.Shown(results[r.Row.ItemId], opens, access.CanReadProperty));
            return new NibrsSubmittedQueueItemDto(kind, r.Submission.ReportingYear, r.Submission.ReportingMonth, r.Submission.Sequence,
                r.Submission.SentOn, item);
        }).ToList();
        return new PagedResult<NibrsSubmittedQueueItemDto>(shown, total, page, request.PageSize);
    }

    /// <summary>
    /// Written into a submission recorded as sent and still waiting (D16): newest submission first, then in the file's order.
    /// Paged in the query: a month's whole file waits for its answer at once.
    /// </summary>
    private static async Task<(List<QueueRow> Rows, int Total, int Page)> AwaitingAsync(
        IQueryable<NibrsSubmissionItem> items, IQueryable<NibrsSubmission> sent, GetNibrsSubmittedQueueQuery request,
        CancellationToken cancellationToken)
    {
        var ordered = items
            .Where(i => i.Outcome == NibrsSubmissionOutcome.Pending)
            .Join(sent.Where(s => s.Status == NibrsSubmissionStatus.Sent), i => i.SubmissionId, s => s.Id,
                (i, s) => new { s.ReportingYear, s.ReportingMonth, s.Sequence, s.SentOn, Item = i })
            .OrderByDescending(x => x.Sequence)
            .ThenBy(x => x.Item.DeleteLine ?? x.Item.FirstLine)
            .ThenBy(x => x.Item.Id)
            .Select(x => new QueueRow(
                new QueueSubmission(x.ReportingYear, x.ReportingMonth, x.Sequence, x.SentOn),
                new ItemRow(
                    x.Item.SubmissionId, x.Item.Id, x.Item.SourceKind, x.Item.SourceId, x.Item.SourceRecordNumber, x.Item.ReportType,
                    x.Item.Action, x.Item.Held, x.Item.HoldReasons, x.Item.HeldRules, x.Item.HeldRuleCount, x.Item.ReportNumber,
                    x.Item.DeleteNumber, x.Item.FirstLine, x.Item.LastLine, x.Item.DeleteLine, x.Item.Outcome, x.Item.OutcomeAtUtc,
                    x.Item.OutcomeSource, x.Item.RejectedAfterAcceptance, x.Item.ContributingRecords)));
        return await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
    }

    /// <summary>
    /// The rejected items that are their report's latest at the state (a later submission that carried the report answers for
    /// it now), newest outcome first. For <see cref="NibrsSubmittedQueueKind.Rejected"/>, only those whose report is still the
    /// one sent (D3, <see cref="NibrsEarlierItem.RejectedUnchanged"/>), not in a submission prepared or sent since (D16) and, sent
    /// as a first report, in the range the preparation takes one from (D3, D21), which takes the report as it stands: each is built as
    /// the agency's, in system mode and pinned to the agency, as the preparation builds it (D18), so what this reader may not
    /// see changes nothing about which rows there are, and compared there, nothing of it returned. A report that cannot be built
    /// is kept, logged: whether it changed is not known, and the preparation still has it to send. Read whole and paged here,
    /// each built once per page read: the rejections not yet corrected or superseded are usually few, but a file rejected
    /// whole makes them as many as it held (the owner's question on #667; revisited with the volume work, as #644 Q6).
    /// </summary>
    private async Task<(List<QueueRow> Rows, int Total, int Page)> RejectedAsync(
        IQueryable<NibrsSubmissionItem> items, NibrsSubmittedQueueKind kind, Guid jurisdictionId, Guid agencyId,
        GetNibrsSubmittedQueueQuery request, CancellationToken cancellationToken)
    {
        // After acceptance the state holds the report, so a rejection marked resolved is done (D15); otherwise it holds nothing,
        // and a resolved one is still to be sent again, as the preparation's rule counts it (NibrsEarlierItem.Rejected).
        var afterAcceptance = kind == NibrsSubmittedQueueKind.RejectedAfterAcceptance;
        var candidates = await items
            .Where(i => afterAcceptance
                ? i.RejectedAfterAcceptance && i.Outcome == NibrsSubmissionOutcome.Rejected
                : !i.RejectedAfterAcceptance && (i.Outcome == NibrsSubmissionOutcome.Rejected || i.Outcome == NibrsSubmissionOutcome.Resolved))
            .Select(i => new ItemRow(
                i.SubmissionId, i.Id, i.SourceKind, i.SourceId, i.SourceRecordNumber, i.ReportType, i.Action, i.Held, i.HoldReasons,
                i.HeldRules, i.HeldRuleCount, i.ReportNumber, i.DeleteNumber, i.FirstLine, i.LastLine, i.DeleteLine, i.Outcome,
                i.OutcomeAtUtc, i.OutcomeSource, i.RejectedAfterAcceptance, i.ContributingRecords))
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0)
            return ([], 0, 1);

        var submissionIds = candidates.Select(c => c.SubmissionId).Distinct().ToList();
        var submissionsOf = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.AgencyId == agencyId && submissionIds.Contains(s.Id))
            .Select(s => new { s.Id, Submission = new QueueSubmission(s.ReportingYear, s.ReportingMonth, s.Sequence, s.SentOn) })
            .ToDictionaryAsync(s => s.Id, s => s.Submission, cancellationToken);
        var latest = await NibrsDueReports.LatestSentItemsAsync(db, agencyId, candidates.Select(c => c.SourceId!.Value).ToList(), cancellationToken);
        // A report the clerk has added to a submission prepared or sent since waits for that one (D16): not to be added again.
        var waiting = kind == NibrsSubmittedQueueKind.Rejected
            ? await NibrsDueReports.AwaitingOutcomeAsync(db, agencyId, cancellationToken)
            : [];
        var rows = candidates
            .Where(c => !waiting.Contains((c.SourceKind!.Value, c.SourceId!.Value)))
            .Where(c => submissionsOf.ContainsKey(c.SubmissionId)
                        && latest.TryGetValue((c.SourceKind!.Value, c.SourceId!.Value), out var at)
                        && at.Sequence == submissionsOf[c.SubmissionId].Sequence)
            .Select(c => new QueueRow(submissionsOf[c.SubmissionId], c))
            .ToList();

        if (kind == NibrsSubmittedQueueKind.Rejected && rows.Count > 0)
        {
            var unchanged = new List<QueueRow>();
            // The agency's report, whatever this reader may see: every read pinned to the agency (D18).
            using (SystemAccess.Begin())
            {
                var settings = await NibrsSubmissionSettings.ReadAsync(db, agencyId, cancellationToken);
                var today = settings.Today(DateTime.UtcNow);
                // D3 and D21 as the preparation applies them to a first report (NibrsDueWindow, here for the current month): from
                // the start month, a Group B one from the previous calendar year, and dated, so a report it would neither send nor
                // list is not shown as one to send again.
                var window = settings.StartMonth is { } start ? NibrsDueWindow.For(start, today.Year, today.Month, today) : null;
                var sourceIds = rows.Select(r => r.Row.SourceId!.Value).ToList();
                var states = (await db.NibrsReportStates.AsNoTracking()
                        .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId && sourceIds.Contains(s.SourceId))
                        .ToListAsync(cancellationToken))
                    .ToDictionary(s => (s.SourceKind, s.SourceId));
                foreach (var row in rows)
                {
                    var source = (row.Row.SourceKind!.Value, row.Row.SourceId!.Value);
                    try
                    {
                        var current = await NibrsReportSources.CurrentAsync(db, jurisdictionId, agencyId, source.Item1, source.Item2, settings.Nibrs, cancellationToken);
                        if (NibrsDueReports.ActionNow(states.GetValueOrDefault(source), current) is { } action
                            && (action != NibrsSubmissionAction.Report || window is null
                                || (current.Report?.Keys.Date is { } date
                                    && (current.Report.ReportType == NibrsReportType.GroupAIncident ? window.TakesNewGroupA(date) : window.TakesNewGroupB(date))))
                            && latest[source].RejectedUnchanged(action, current.Fingerprint))
                        {
                            unchanged.Add(row);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "NIBRS work queue: the report of {SourceKind} {SourceId} could not be built; it is listed as rejected.",
                            source.Item1, source.Item2);
                        unchanged.Add(row);
                    }
                }
            }
            rows = unchanged;
        }

        var ordered = rows
            .OrderByDescending(r => r.Row.OutcomeAtUtc)
            .ThenByDescending(r => r.Submission.Sequence)
            .ThenBy(r => r.Row.DeleteLine ?? r.Row.FirstLine)
            .ThenBy(r => r.Row.ItemId)
            .ToList();
        var lastPage = Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        return (ordered.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList(), ordered.Count, page);
    }

    private sealed record QueueSubmission(int ReportingYear, int ReportingMonth, int Sequence, DateOnly? SentOn);

    private sealed record QueueRow(QueueSubmission Submission, ItemRow Row);
}

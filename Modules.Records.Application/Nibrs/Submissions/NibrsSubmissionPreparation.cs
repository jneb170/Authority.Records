using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Review;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// What the clerk added to a preparation (roadmap 1.15, D3 (f)): reports the last preparation listed rather than took
/// (<paramref name="Include"/>: rejected and unchanged, or deleted at the state and reportable again), and every rejected
/// item of an earlier submission (<paramref name="IncludeRejectedFrom"/>: a file refused for a reason outside the records).
/// A report named here that is not listed is not taken because of it: only what is due is. The submission keeps them
/// (<see cref="NibrsSubmission.IncludedReports"/>, <see cref="NibrsSubmission.IncludeRejectedFrom"/>), and the preparation
/// reads them from it, so a run after a crash builds the same items.
/// </summary>
public sealed record NibrsPreparationInputs(IReadOnlyCollection<NibrsReportSource> Include, Guid? IncludeRejectedFrom)
{
    public static NibrsPreparationInputs None { get; } = new([], null);
}

/// <summary>How a preparation ended.</summary>
public enum NibrsPreparationOutcome
{
    /// <summary>Its items and file are saved and it is <see cref="NibrsSubmissionStatus.Prepared"/>.</summary>
    Prepared,

    /// <summary>It was not being prepared when the run began or ended (already prepared, or gone): nothing was changed.</summary>
    NotPreparing,
}

/// <summary>What one run did, for the worker's log: counts and the ids of reports that could not be built, never a value.</summary>
public sealed record NibrsPreparationResult(
    NibrsPreparationOutcome Outcome, int Items, int Held, int FileLines, IReadOnlyList<NibrsReportBuildFailure> Failures)
{
    public static NibrsPreparationResult NotPreparing { get; } = new(NibrsPreparationOutcome.NotPreparing, 0, 0, 0, []);
}

/// <summary>A report whose build threw: held with a neutral reason, and logged by its ids.</summary>
public sealed record NibrsReportBuildFailure(NibrsReportSourceKind Kind, Guid Id, Exception Error);

/// <summary>
/// The request itself cannot be prepared (no start month, a month before it, the ORI or format changed since it was
/// requested): the submission fails with <see cref="Exception.Message"/>, which names no record.
/// </summary>
public sealed class NibrsPreparationRefusedException(string neutralReason) : Exception(neutralReason);

/// <summary>
/// Builds one month's submission (roadmap 1.15, "What a month's submission carries"; D3 to D5, D10, D19 to D21, D24): the
/// steps <c>NibrsSubmissionWorker</c> runs for a submission it finds <see cref="NibrsSubmissionStatus.Preparing"/>.
/// <list type="number">
/// <item>Re-evaluates the agency's accepted reports of the current and previous calendar year against their records (D19,
/// <see cref="NibrsReportRecheck"/>), so a missed event or a deploy that changed the projection leaves no recent change
/// unsent.</item>
/// <item>Finds what is due (D3, <see cref="NibrsDueReports"/>): never-accepted incidents dated from the start month to M,
/// never-accepted Group B apprehensions dated in D3 (b)'s window, replacements and deletes, leaving out what awaits an
/// outcome at the state (D16).</item>
/// <item>Builds each report as the agency's (<see cref="NibrsReportSources"/>, <see cref="IncidentNibrsContext"/>), runs the
/// check, and holds what D5 and D21 hold; lists, held with a reason and no rule, what D3 leaves for the clerk to add.</item>
/// <item>Writes the file in order (D11, the state's <see cref="INibrsSubmissionWriter"/>), holding what the writer refuses
/// (D10), with each item's lines and contributing records, and the zero report when asked for and allowed (D20).</item>
/// <item>Stores everything in one save and marks the submission prepared.</item>
/// </list>
/// System mode throughout (D18): it reads every record of the agency whatever any reader may see, restricted, juvenile
/// and sealed ones included, since the file is complete or wrong. Every read is pinned to the submission's agency. Nothing
/// is saved until the end but D19's report rows, so a run stopped part way (a crash, a shutdown) leaves the submission
/// preparing, and the next run builds it again from nothing. A report that cannot be built is held with a neutral reason
/// and logged, so one bad record does not stop the agency's month.
/// </summary>
public static class NibrsSubmissionPreparation
{
    /// <summary>Incidents read and built together.</summary>
    internal const int PageSize = 50;

    public static async Task<NibrsPreparationResult> RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid submissionId, ILogger logger, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();

        var requested = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.Id == submissionId && s.JurisdictionId == jurisdictionId)
            .Select(s => new Requested(s.AgencyId, s.Status, s.ReportingYear, s.ReportingMonth, s.Sequence, s.Format, s.Ori,
                s.ReportsCargoTheft, s.ZeroReportRequested, s.IncludedReports, s.IncludeRejectedFrom))
            .SingleOrDefaultAsync(cancellationToken);
        if (requested is null || requested.Status != NibrsSubmissionStatus.Preparing)
            return NibrsPreparationResult.NotPreparing;
        // The clerk's additions, as kept with the request (D3 (f)).
        var inputs = new NibrsPreparationInputs(NibrsReportSource.Split(requested.IncludedReports), requested.IncludeRejectedFrom);

        var agencyId = requested.AgencyId;
        var settings = await NibrsSubmissionSettings.ReadAsync(db, agencyId, cancellationToken);
        var today = settings.Today(DateTime.UtcNow);
        var window = Refuse(requested, settings, today);

        // 1. D19: the recent accepted reports, re-evaluated and saved, so the stored statuses read below are current.
        var recent = await NibrsDueReports.Recent(db, jurisdictionId, agencyId, window.RecentFrom)
            .OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(cancellationToken);
        var recheckFailed = 0;
        foreach (var page in recent.Chunk(NibrsReportRecheck.PageSize))
        {
            try
            {
                recheckFailed += (await NibrsReportRecheck.ApplyAsync(db, jurisdictionId, agencyId, page, logger, cancellationToken)).Failed;
            }
            catch (DbUpdateConcurrencyException)
            {
                // The tracker saved one of the page's rows meanwhile (a user changed its record): that save made the row
                // current. The page's changes are let go and the page re-evaluated once, read afresh; a second conflict
                // leaves its rows as the tracker keeps them.
                db.DetachAllTracked();
                try
                {
                    recheckFailed += (await NibrsReportRecheck.ApplyAsync(db, jurisdictionId, agencyId, page, logger, cancellationToken)).Failed;
                }
                catch (DbUpdateConcurrencyException)
                {
                    db.DetachAllTracked();
                    recheckFailed += page.Length;
                }
            }
        }
        if (recheckFailed > 0)
        {
            // Each is logged by its ids; its stored status is left as it was, so it is taken as that status says.
            logger.LogWarning("NIBRS submission {SubmissionId}: {Count} recent accepted reports could not be re-evaluated (D19).",
                submissionId, recheckFailed);
        }

        // 2. What is due (D3), leaving out what awaits an outcome at the state (D16).
        var review = await IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Incident, cancellationToken);
        var arrestReview = await ArrestReviewSupport.GetPolicyAsync(db, agencyId, cancellationToken);
        var run = new Run(db, jurisdictionId, requested, settings, window, today, review.ApprovalRequired, arrestReview.ApprovalRequired, logger);
        await run.FindDueAsync(inputs, cancellationToken);

        // 3. Each report built, checked and held or not.
        await run.BuildAsync(cancellationToken);

        // 4. The file: what is not held, in the writer's order, and the zero report when asked for and allowed.
        var file = await run.WriteAsync(submissionId, cancellationToken);

        // 5. One save: the items, the file and the status together.
        var submission = await db.NibrsSubmissions
            .SingleOrDefaultAsync(s => s.Id == submissionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken);
        if (submission is null || submission.Status != NibrsSubmissionStatus.Preparing)
            return NibrsPreparationResult.NotPreparing;
        if (submission.Items.Count > 0)
            submission.RestartPreparation();

        foreach (var entry in run.Entries(file))
            submission.AddItem(entry);
        var content = file.Lines.Count == 0 ? null : new NibrsSubmissionFileContent(file.FileName, file.ToBytes(), file.Lines.Count);
        var stored = submission.MarkPrepared(content, DateTime.UtcNow);
        if (stored is not null)
            db.NibrsSubmissionFiles.Add(stored);
        await db.SaveChangesAsync(cancellationToken);

        return new NibrsPreparationResult(
            NibrsPreparationOutcome.Prepared, submission.Items.Count, submission.HeldCount, submission.FileLineCount, run.Failures);
    }

    /// <summary>
    /// Refuses a request that can't be built as asked, which the command checks too (PR 4b) but may have changed since:
    /// the start month unset or after M, the ORI or the state's format changed. A report never decides these.
    /// </summary>
    private static NibrsDueWindow Refuse(Requested requested, NibrsSubmissionSettings settings, DateOnly today)
    {
        if (settings.StartMonth is not { } start)
        {
            throw new NibrsPreparationRefusedException(
                "The agency's first NIBRS month (NibrsSubmissionStartMonth) is not set. Set it, then prepare the month again.");
        }

        var monthStart = new DateOnly(requested.ReportingYear, requested.ReportingMonth, 1);
        if (monthStart < start)
            throw new NibrsPreparationRefusedException("The month is before the agency's first NIBRS month: nothing before it is sent from here.");
        if (monthStart > today)
            throw new NibrsPreparationRefusedException("The month is after the agency's current month.");
        if (!string.Equals(settings.Ori, requested.Ori, StringComparison.Ordinal))
            throw new NibrsPreparationRefusedException("The agency's ORI changed since this submission was asked for. Prepare the month again.");
        if (settings.Nibrs.ReportsCargoTheft && !requested.ReportsCargoTheft)
        {
            // Turned on since: every report now carries DE 2A, which a file in the 0087 form has no place for (D8).
            throw new NibrsPreparationRefusedException("The agency began reporting cargo theft since this submission was asked for. Prepare the month again.");
        }
        if (settings.State.NibrsSubmissionFormat != requested.Format)
            throw new NibrsPreparationRefusedException("The agency's state, and so its file format, changed since this submission was asked for. Prepare the month again.");

        return NibrsDueWindow.For(start, requested.ReportingYear, requested.ReportingMonth, today);
    }

    private sealed record Requested(
        Guid AgencyId, NibrsSubmissionStatus Status, int ReportingYear, int ReportingMonth, int Sequence, NibrsSubmissionFormat Format,
        string Ori, bool ReportsCargoTheft, bool ZeroReportRequested, string? IncludedReports, Guid? IncludeRejectedFrom);

    /// <summary>One report the preparation considers, from what made it due to what the file did with it.</summary>
    private sealed class Candidate(NibrsReportSourceKind kind, Guid id, long? recordNumber, NibrsReportState? state)
    {
        public NibrsReportSourceKind Kind { get; } = kind;
        public Guid Id { get; } = id;
        public long? RecordNumber { get; set; } = recordNumber;

        /// <summary>The report the state holds, or deleted (D3: then treated as never accepted); null when never accepted.</summary>
        public NibrsReportState? State { get; } = state;

        public bool HeldByState => State is { Status: not NibrsReportStatus.Deleted };

        public NibrsSubmissionAction Action { get; set; }
        public NibrsReportAssessment? Current { get; set; }
        public NibrsAcceptedReport? Accepted { get; set; }
        public IReadOnlyList<NibrsContributingRecord> Contributing { get; set; } = [];
        public List<string> Reasons { get; } = [];
        public List<string> Rules { get; } = [];

        /// <summary>Not part of the submission: no longer due once built (not a report now, dated outside the range, unchanged).</summary>
        public bool Skipped { get; set; }

        public bool Held => Reasons.Count > 0;

        /// <summary>Listed because the state deleted it (an incident referred to another agency): not this agency's report now.</summary>
        public bool ListedDeletedAtState { get; set; }

        /// <summary>The report could not be built, so its date is unknown: a zero report is refused beside it.</summary>
        public bool Unbuilt { get; set; }

        public NibrsFileEntry? FileEntry { get; set; }
        public NibrsFileItem? Written { get; set; }

        public INibrsReport? Report => Current?.Report;
    }

    private sealed class Run(
        IApplicationDbContext db, Guid jurisdictionId, Requested requested, NibrsSubmissionSettings settings, NibrsDueWindow window,
        DateOnly today, bool approvalRequired, bool arrestApprovalRequired, ILogger logger)
    {
        private readonly Guid _agencyId = requested.AgencyId;
        private readonly List<Candidate> _candidates = [];
        private readonly List<NibrsReportBuildFailure> _failures = [];
        private HashSet<(NibrsReportSourceKind, Guid)> _include = [];
        private Dictionary<(NibrsReportSourceKind Kind, Guid Id), NibrsEarlierItem> _earlier = [];

        public IReadOnlyList<NibrsReportBuildFailure> Failures => _failures;

        public async Task FindDueAsync(NibrsPreparationInputs inputs, CancellationToken cancellationToken)
        {
            _include = inputs.Include.Select(r => (r.Kind, r.Id)).ToHashSet();
            if (inputs.IncludeRejectedFrom is { } earlier)
                _include.UnionWith(await NibrsDueReports.RejectedInAsync(db, _agencyId, earlier, cancellationToken));

            var pending = await NibrsDueReports.AwaitingOutcomeAsync(db, _agencyId, cancellationToken);
            var seen = new HashSet<(NibrsReportSourceKind, Guid)>();
            void Add(Candidate candidate)
            {
                if (!pending.Contains((candidate.Kind, candidate.Id)) && seen.Add((candidate.Kind, candidate.Id)))
                    _candidates.Add(candidate);
            }

            // D3 (c) and (d): replacements and deletes, from the stored status (current for D19's window, just saved).
            var actionable = await NibrsDueReports.ChangedOrDeletionNeeded(db, jurisdictionId, _agencyId)
                .OrderBy(s => s.Id).ToListAsync(cancellationToken);
            foreach (var state in actionable)
                Add(new Candidate(state.SourceKind, state.SourceId, state.SourceRecordNumber, state));

            // Report rows the state deleted: their records, reportable again, are listed rather than taken (D3).
            var deleted = (await db.NibrsReportStates.AsNoTracking()
                    .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == _agencyId && s.Status == NibrsReportStatus.Deleted)
                    .OrderBy(s => s.Id)
                    .ToListAsync(cancellationToken))
                .GroupBy(s => (s.SourceKind, s.SourceId))
                .ToDictionary(g => g.Key, g => g.First());

            // D3 (a): never-accepted incidents that may be dated from the start month to M (the built DE 3 decides).
            var incidents = await NibrsDueReports.ReportableIncidents(db, jurisdictionId, _agencyId, settings.State)
                .DatedBetween(window.StartMonth, window.MonthEnd, settings.Nibrs.TimeZone, marginDays: 1)
                .NotHeldByState(db, _agencyId, deletedAtStateToo: true)
                .OrderBy(i => i.Id)
                .Select(i => new { i.Id, i.RecordNumber })
                .ToListAsync(cancellationToken);
            foreach (var incident in incidents)
                Add(new Candidate(NibrsReportSourceKind.Incident, incident.Id, incident.RecordNumber, deleted.GetValueOrDefault((NibrsReportSourceKind.Incident, incident.Id))));

            // D3 (b): never-accepted Group B reports, each an apprehension classified Group B whose primary record has
            // no report the state holds, dated in the window that also bounds what is classified.
            var set = await NibrsArresteeLoader.ForWindowAsync(db, jurisdictionId, window.GroupBFrom, window.MonthEnd, settings.Nibrs, cancellationToken);
            var primaries = set.Apprehensions
                .Where(a => NibrsGroupBArrestReport.WhyNotReported(a.Apprehension, a.Report, a.Apprehension.Primary.Kind, a.Apprehension.Primary.Id) is null
                            && window.TakesNewGroupB(a.Apprehension.Primary.ArrestDate))
                .Select(a => a.Apprehension.Primary)
                .ToList();
            var heldByState = await HeldByStateAsync(primaries.Select(p => p.Id).ToList(), cancellationToken);
            foreach (var primary in primaries)
            {
                var kind = NibrsReportSources.FromArrestKind(primary.Kind);
                if (!heldByState.Contains(primary.Id))
                    Add(new Candidate(kind, primary.Id, primary.RecordNumber, deleted.GetValueOrDefault((kind, primary.Id))));
            }

            _earlier = await NibrsDueReports.LatestSentItemsAsync(db, _agencyId, _candidates.Select(c => c.Id).ToList(), cancellationToken);
        }

        private async Task<HashSet<Guid>> HeldByStateAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        {
            var held = new HashSet<Guid>();
            foreach (var page in ids.Chunk(500))
            {
                held.UnionWith(await db.NibrsReportStates.AsNoTracking()
                    .Where(s => s.AgencyId == _agencyId && s.SourceKind != NibrsReportSourceKind.Incident
                                && s.Status != NibrsReportStatus.Deleted && page.Contains(s.SourceId))
                    .Select(s => s.SourceId)
                    .ToListAsync(cancellationToken));
            }
            return held;
        }

        public async Task BuildAsync(CancellationToken cancellationToken)
        {
            foreach (var page in _candidates.Where(c => c.Kind == NibrsReportSourceKind.Incident).Chunk(PageSize))
            {
                var ids = page.Select(c => c.Id).ToList();
                var incidents = (await db.Incidents.AsNoTracking()
                        .Where(i => ids.Contains(i.Id) && i.JurisdictionId == jurisdictionId && i.AgencyId == _agencyId)
                        .ToListAsync(cancellationToken))
                    .ToDictionary(i => i.Id);
                foreach (var candidate in page)
                    await BuildAsync(candidate, () => BuildIncidentAsync(candidate, incidents.GetValueOrDefault(candidate.Id), cancellationToken));
            }

            foreach (var candidate in _candidates.Where(c => c.Kind != NibrsReportSourceKind.Incident))
                await BuildAsync(candidate, () => BuildGroupBAsync(candidate, cancellationToken));
        }

        private async Task BuildAsync(Candidate candidate, Func<Task<BuiltReport>> build)
        {
            BuiltReport built;
            try
            {
                built = await build();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Ids only: the log names the record, never its data. The report stays due and is held here.
                _failures.Add(new NibrsReportBuildFailure(candidate.Kind, candidate.Id, ex));
                candidate.Unbuilt = true;
                candidate.Action = candidate.State switch
                {
                    { Status: NibrsReportStatus.ChangedSinceAcceptance } => NibrsSubmissionAction.Replace,
                    { Status: NibrsReportStatus.DeletionNeeded } => NibrsSubmissionAction.Delete,
                    _ => NibrsSubmissionAction.Report,
                };
                candidate.Reasons.Add(NibrsHoldReasons.NotBuilt);
                return;
            }

            Decide(candidate, built);
        }

        private async Task<BuiltReport> BuildIncidentAsync(Candidate candidate, Incident? incident, CancellationToken cancellationToken)
        {
            if (incident is null)
            {
                // Deleted since (the filters hide it): a delete if the state holds its report, else nothing to send.
                return new BuiltReport(NibrsReportAssessment.NotReportedFor(new NibrsNotReported(NibrsNotReportedReason.Deleted, "The incident is deleted.")),
                    [], [], AwaitsApproval: false);
            }

            candidate.RecordNumber = incident.RecordNumber;
            var (context, arrests, _) = await IncidentNibrsContext.BuildWithArrestsAsync(db, incident, settings.Nibrs, cancellationToken);
            var current = NibrsReportSources.Assess(incident, context);
            var errors = current.Report is null
                ? []
                : NibrsIncidentCheck.Run(incident, context).Where(f => f.Severity == NibrsFindingSeverity.Error).ToList();
            var contributing = arrests.ArresteesOn(incident.Id)
                .SelectMany(a => a.Apprehension.Records)
                .Select(r => new NibrsContributingRecord(NibrsReportSources.FromArrestKind(r.Kind), r.Id))
                .Distinct()
                .ToList();
            return new BuiltReport(current, errors, contributing, AwaitsApproval: AwaitsApproval(incident));
        }

        private async Task<BuiltReport> BuildGroupBAsync(Candidate candidate, CancellationToken cancellationToken)
        {
            var kind = NibrsReportSources.ToArrestKind(candidate.Kind);
            var set = await NibrsArresteeLoader.ForRecordAsync(db, jurisdictionId, kind, candidate.Id, settings.Nibrs, cancellationToken);
            var classified = set.Containing(kind, candidate.Id);
            var current = NibrsReportSources.AssessGroupB(classified, kind, candidate.Id, settings.Nibrs);
            // D5 (owner ruling 4 on #634): every arrest behind the report, or the record itself when it is no longer classified.
            var arrestIds = classified is null
                ? (kind == NibrsArrestSourceKind.Arrest ? [candidate.Id] : [])
                : classified.Apprehension.Records.Where(r => r.Kind == NibrsArrestSourceKind.Arrest).Select(r => r.Id).ToList();
            var awaitsApproval = await ArrestAwaitsApprovalAsync(arrestIds, cancellationToken);
            // The apprehension's other records, on every path: what holds the report (an arrest awaiting review) may be one of
            // them, so a reader is told of it only where they may open them all (NibrsHeldDetail).
            var contributing = classified is null
                ? []
                : classified.Apprehension.Records
                    .Where(r => !(r.Kind == kind && r.Id == candidate.Id))
                    .Select(r => new NibrsContributingRecord(NibrsReportSources.FromArrestKind(r.Kind), r.Id))
                    .Distinct()
                    .ToList();
            if (classified is null || current.Report is null)
                return new BuiltReport(current, [], contributing, AwaitsApproval: awaitsApproval);

            if (classified.Apprehension.Records.FirstOrDefault(r => r.Kind == kind && r.Id == candidate.Id) is { } own)
                candidate.RecordNumber = own.RecordNumber;
            var errors = NibrsArrestCheck.Run(classified.Apprehension, classified.Report, new NibrsArrestCheckContext(settings.Ori, today))
                .Where(f => f.Severity == NibrsFindingSeverity.Error)
                .ToList();
            return new BuiltReport(current, errors, contributing, AwaitsApproval: awaitsApproval);
        }

        /// <summary>
        /// D5 for a Group B report (owner ruling 4 on #634), by the same policy rule as an incident's
        /// (<see cref="AwaitsApproval(Incident)"/>, <see cref="Arrest.CloseNeedsApproval"/>): an arrest behind it whose review
        /// is pending, whatever the policy; or open and Returned or Amended while the agency requires approval of arrest reports
        /// (<c>ReportApprovalRequired</c> naming Arrest). An arrest is never reopened, and a citation has no review. Its
        /// delete is held too, as an incident's is: what the review decides may make it a report again.
        /// </summary>
        private async Task<bool> ArrestAwaitsApprovalAsync(IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
        {
            if (arrestIds.Count == 0)
                return false;
            var arrests = await db.Arrests.AsNoTracking()
                .Where(a => arrestIds.Contains(a.Id) && a.JurisdictionId == jurisdictionId && a.AgencyId == _agencyId)
                .Select(a => new { a.Status, a.ReviewStatus })
                .ToListAsync(cancellationToken);
            // Arrest.CloseNeedsApproval's rule: a closed arrest left Returned while the agency did not review is never trapped.
            return arrests.Any(a => a.ReviewStatus == ReviewStatuses.Pending
                                    || (arrestApprovalRequired && a.Status == RecordStatus.Open
                                        && a.ReviewStatus is ReviewStatuses.Returned or ReviewStatuses.Amended));
        }

        /// <summary>
        /// D5: a report whose incident waits for a supervisor (1.1), for the four review statuses D5 names, with the policy
        /// as the incident's close rule applies it (<see cref="Incident.CloseNeedsApproval"/>): a review pending, whatever
        /// the policy; Returned, Reopened or Amended only while the agency requires approval of incidents, since once it no
        /// longer does nobody approves them and they close as they are. A voided incident is never reviewed again, so its
        /// delete is not held for one.
        /// </summary>
        private bool AwaitsApproval(Incident incident) =>
            incident.Status != RecordStatus.Voided
            && (incident.ReviewStatus == ReviewStatuses.Pending
                || (approvalRequired && incident.ReviewStatus is ReviewStatuses.Returned or ReviewStatuses.Reopened or ReviewStatuses.Amended));

        /// <summary>What the submission does with one built report, and what holds it (D3 to D5, D21).</summary>
        private void Decide(Candidate candidate, BuiltReport built)
        {
            candidate.Current = built.Current;
            candidate.Contributing = built.Contributing;
            var report = built.Current.Report;

            if (!candidate.HeldByState)
            {
                // Never accepted, or deleted at the state: a first report, dated in D3's range.
                if (report is null || DateOf(report) is not { } date
                    || !(report.ReportType == NibrsReportType.GroupAIncident ? window.TakesNewGroupA(date) : window.TakesNewGroupB(date)))
                {
                    candidate.Skipped = true;
                    return;
                }

                candidate.Action = NibrsSubmissionAction.Report;
                var included = _include.Contains((candidate.Kind, candidate.Id));
                if (candidate.State is { Status: NibrsReportStatus.Deleted } && !included && !HalfOfAReplacement(candidate))
                {
                    candidate.Reasons.Add(NibrsHoldReasons.DeletedAtState);
                    candidate.ListedDeletedAtState = true;
                }
                if (!included && RejectedUnchanged(candidate))
                    candidate.Reasons.Add(NibrsHoldReasons.RejectedUnchanged);
            }
            else
            {
                var state = candidate.State!;
                var (status, _) = state.Evaluate(built.Current);
                if (status is not (NibrsReportStatus.ChangedSinceAcceptance or NibrsReportStatus.DeletionNeeded))
                {
                    // The stored status was out of date (older than D19's window): nothing to send.
                    candidate.Skipped = true;
                    return;
                }

                candidate.Action = status == NibrsReportStatus.ChangedSinceAcceptance ? NibrsSubmissionAction.Replace : NibrsSubmissionAction.Delete;
                var (accepted, unreadable) = AcceptedOf(state);
                candidate.Accepted = accepted;
                if (unreadable is not null)
                    candidate.Reasons.Add(unreadable);
                if (state.AcceptedDate is { } acceptedDate && window.BeforeStart(acceptedDate))
                    candidate.Reasons.Add(NibrsHoldReasons.BeforeStartMonth);
                if (!_include.Contains((candidate.Kind, candidate.Id)) && RejectedUnchanged(candidate))
                    candidate.Reasons.Add(NibrsHoldReasons.RejectedUnchanged);
            }

            // D5: errors hold a report when the agency says so. A delete has none (its record is no longer that report, so the
            // check has nothing to run on), and is never held for them: it carries only the accepted keys.
            if (built.Errors.Count > 0 && settings.HoldsReportsWithErrors)
            {
                candidate.Reasons.Add(NibrsHoldReasons.CheckErrors(built.Errors.Count));
                candidate.Rules.AddRange(built.Errors.Select(e => e.ErrorNumber).Where(n => n.Length > 0));
            }

            if (built.AwaitsApproval)
                candidate.Reasons.Add(candidate.Kind == NibrsReportSourceKind.Incident ? NibrsHoldReasons.AwaitsApproval : NibrsHoldReasons.ArrestAwaitsApproval);

            if (!candidate.Held)
            {
                candidate.FileEntry = candidate.Action switch
                {
                    NibrsSubmissionAction.Report => NibrsFileEntry.First(report!),
                    NibrsSubmissionAction.Replace => NibrsFileEntry.Replacement(candidate.Accepted!, report!),
                    _ => NibrsFileEntry.Deletion(candidate.Accepted!),
                };
            }
        }

        /// <summary>
        /// D3: the report's latest item at the state was rejected (or the rejection marked resolved) and the report is still
        /// the one sent, so resending it gets the same error: listed for the clerk to add, not taken.
        /// </summary>
        private bool RejectedUnchanged(Candidate candidate)
        {
            if (!_earlier.TryGetValue((candidate.Kind, candidate.Id), out var latest) || !latest.Rejected)
                return false;
            if (candidate.Action == NibrsSubmissionAction.Delete || latest.Action == NibrsSubmissionAction.Delete)
                return candidate.Action == latest.Action;

            // A replacement after a rejected first report sends a delete first: the state held a copy the agency had not
            // recorded (056, 759; recorded since as the state's copy), which the delete clears, so this is not the file
            // that was refused. A first report after a rejected replacement repeats the replacement's report (its delete
            // went through, PR 5's halves), so it is.
            if (candidate.Action == NibrsSubmissionAction.Replace && latest.Action == NibrsSubmissionAction.Report)
                return false;
            return string.Equals(latest.Fingerprint, candidate.Current?.Fingerprint, StringComparison.Ordinal);
        }

        /// <summary>
        /// The state deleted the report as half of a replacement it otherwise refused (the delete accepted, the report
        /// rejected: PR 5 records the deletion), not because the incident went to another agency: the report is the
        /// agency's still and is sent again, with no delete, once corrected (<see cref="RejectedUnchanged"/> lists it until).
        /// </summary>
        private bool HalfOfAReplacement(Candidate candidate) =>
            _earlier.TryGetValue((candidate.Kind, candidate.Id), out var latest) && latest.Rejected
            && latest.Action == NibrsSubmissionAction.Replace;

        /// <summary>
        /// What the state holds, as a delete names it (D4): the stored keys, and whether it was a standalone Texas Segment 9
        /// (D12), read from the accepted projection. Where that cannot be read (a copy the state holds that the agency never
        /// recorded, or a projection unreadable now), a Group B or FBI-format delete is named by the keys alone, and a Texas
        /// Group A delete is held rather than guessed (PR 2's note).
        /// </summary>
        private (NibrsAcceptedReport? Accepted, string? Held) AcceptedOf(NibrsReportState state)
        {
            // Read whatever projection version it was accepted under: a version raised since marks every accepted report
            // "resubmit it whole" (1.10N D13), and only its shape is needed here.
            var projection = NibrsReportJson.TryReadAnyVersion(state.AcceptedProjection);
            if (projection is not null)
                return (new NibrsAcceptedReport(state.ReportType, state.Keys, NibrsAcceptedReport.IsStandaloneSegment9(projection)), null);
            if (state.ReportType == NibrsReportType.GroupAIncident && requested.Format == NibrsSubmissionFormat.TexasDpsFlatFile)
                return (null, state.AcceptedProjection.Length == 0 ? NibrsHoldReasons.StateCopyShapeUnknown : NibrsHoldReasons.AcceptedUnreadable);
            return (new NibrsAcceptedReport(state.ReportType, state.Keys, StandaloneSegment9: false), null);
        }

        public async Task<NibrsSubmissionFile> WriteAsync(Guid submissionId, CancellationToken cancellationToken)
        {
            var writer = NibrsSubmissionWriters.For(requested.Format);
            var header = new NibrsSubmissionHeader(requested.Ori, requested.ReportingYear, requested.ReportingMonth, today, requested.ReportsCargoTheft);
            var written = _candidates.Where(c => c.FileEntry is not null).ToList();

            var zeroReport = false;
            if (requested.ZeroReportRequested)
            {
                var conflict = ZeroReportConflictHere()
                               ?? await NibrsDueReports.ZeroReportConflictAtStateAsync(
                                   db, jurisdictionId, _agencyId, window.MonthStart, window.MonthEnd, cancellationToken)
                               ?? await ZeroReportConflictAwaitingAsync(cancellationToken);
                zeroReport = conflict is null;
                if (conflict is not null)
                    logger.LogInformation("NIBRS submission {SubmissionId}: the zero report asked for is not written. {Reason}", submissionId, conflict);
            }

            // D9: the file is named by the submission's number within its month.
            var fileNumber = await db.NibrsSubmissions.AsNoTracking()
                .CountAsync(s => s.AgencyId == _agencyId && s.ReportingYear == requested.ReportingYear
                                 && s.ReportingMonth == requested.ReportingMonth && s.Sequence <= requested.Sequence, cancellationToken);

            var file = writer.WriteFile(header, written.Select(c => c.FileEntry!).ToList(), zeroReport, Math.Max(fileNumber, 1));
            for (var i = 0; i < written.Count; i++)
            {
                var item = file.Items[i];
                if (item.IsWritten)
                {
                    written[i].Written = item;
                    continue;
                }

                // D10: what the writer can't write completely is held, its refusals the reasons, each with what it is about.
                foreach (var refusal in item.Result.Refusals)
                {
                    written[i].Reasons.Add(NibrsHoldReasons.Refused(refusal));
                    if (refusal.Rule is { Length: > 0 } rule)
                        written[i].Rules.Add(rule);
                }
                written[i].FileEntry = null;
            }

            _zeroReport = file.ZeroReport is { IsWritten: true } zero ? zero : null;
            if (zeroReport && _zeroReport is null)
            {
                // The writer's own refusal (its check over the file's entries), after the preparation's found none.
                logger.LogInformation("NIBRS submission {SubmissionId}: the writer refused the zero report. {Reasons}", submissionId,
                    string.Join(" ", file.ZeroReport?.Result.Refusals.Select(r => r.Reason) ?? []));
            }
            return file;
        }

        private NibrsFileItem? _zeroReport;

        /// <summary>
        /// D20 over the month's own reports, held or not (a held report is still due, so the month is not empty): one dated in
        /// M (028, 029), one recovering property in M (DE 17), or one that could not be built, whose date is unknown. A delete
        /// does not count here, as the writer counts none; but until the state deletes the report it still holds it, so
        /// <see cref="NibrsDueReports.ZeroReportConflictAtStateAsync"/> refuses the zero report beside a delete of a report
        /// accepted with a date in M (D20's "ever accepted": a zero report and that delete do not go in one file).
        /// </summary>
        private string? ZeroReportConflictHere()
        {
            // A report the state deleted and the clerk did not add is another agency's (a referral): it says nothing about
            // whether anything happened here, as ZeroReportConflictAtStateAsync does not count it either.
            foreach (var candidate in _candidates.Where(c => !c.Skipped && !c.ListedDeletedAtState))
            {
                if (candidate.Unbuilt)
                    return ZeroReportRefusals.ReportNotBuilt;
                if (candidate.Action == NibrsSubmissionAction.Delete || candidate.Report is not { } report)
                    continue;
                if (DateOf(report) is { } date && window.InMonth(date))
                    return report.ReportType == NibrsReportType.GroupAIncident ? ZeroReportRefusals.IncidentInMonth : ZeroReportRefusals.ArrestInMonth;
                if (NibrsDueReports.RecoversIn(report, window.MonthStart, window.MonthEnd))
                    return ZeroReportRefusals.RecoveryInMonth;
            }
            return null;
        }

        /// <summary>D20 over the reports at the state awaiting their outcome (D16), read from each item as written.</summary>
        private async Task<string?> ZeroReportConflictAwaitingAsync(CancellationToken cancellationToken)
        {
            var projections = await NibrsSubmissionFacts.AwaitingOutcome(db, _agencyId)
                .Where(i => i.Projection != null)
                .Select(i => i.Projection)
                .ToListAsync(cancellationToken);
            foreach (var report in projections.Select(NibrsReportJson.TryRead).OfType<INibrsReport>())
            {
                if (DateOf(report) is { } date && window.InMonth(date))
                    return report.ReportType == NibrsReportType.GroupAIncident ? ZeroReportRefusals.IncidentInMonth : ZeroReportRefusals.ArrestInMonth;
                if (NibrsDueReports.RecoversIn(report, window.MonthStart, window.MonthEnd))
                    return ZeroReportRefusals.RecoveryInMonth;
            }
            return null;
        }

        /// <summary>Every item the submission records, with its lines in <paramref name="file"/>.</summary>
        public IEnumerable<NibrsSubmissionEntry> Entries(NibrsSubmissionFile file)
        {
            foreach (var candidate in _candidates.Where(c => !c.Skipped))
            {
                var held = candidate.Held;
                int? first = null, last = null, delete = null;
                if (!held && candidate.Written is { FirstLine: { } start } written)
                {
                    switch (candidate.Action)
                    {
                        case NibrsSubmissionAction.Report:
                            (first, last) = (start, written.LastLine);
                            break;
                        case NibrsSubmissionAction.Replace:
                            // D4: its D first, then the report's lines.
                            (delete, first, last) = (start, start + 1, written.LastLine);
                            break;
                        default:
                            delete = start;
                            break;
                    }
                }

                yield return new NibrsSubmissionEntry
                {
                    Action = candidate.Action,
                    SourceKind = candidate.Kind,
                    SourceId = candidate.Id,
                    SourceRecordNumber = candidate.RecordNumber ?? candidate.State?.SourceRecordNumber ?? 0,
                    Report = held || candidate.Action == NibrsSubmissionAction.Delete ? null : candidate.Report,
                    DeleteKeys = candidate.Action == NibrsSubmissionAction.Report ? null : candidate.State?.Keys,
                    ContributingRecords = candidate.Contributing,
                    HoldReasons = candidate.Reasons,
                    HeldRules = held ? candidate.Rules : [],
                    FirstLine = first,
                    LastLine = last,
                    DeleteLine = delete,
                };
            }

            if (_zeroReport is { FirstLine: { } zeroLine })
            {
                yield return new NibrsSubmissionEntry
                {
                    Action = NibrsSubmissionAction.ZeroReport,
                    FirstLine = zeroLine,
                    LastLine = zeroLine,
                };
            }
        }
    }

    /// <summary>DE 3 of a Group A report, DE 42 of a Group B report.</summary>
    private static DateOnly? DateOf(INibrsReport report) => report switch
    {
        NibrsIncidentReport incident => incident.Administrative.IncidentDate,
        NibrsGroupBArrestReport groupB => groupB.Arrestee.ArrestDate,
        _ => report.Keys.Date,
    };

    /// <summary>A report built as the agency's: its assessment, the check's errors, the arrests and citations behind it.</summary>
    private sealed record BuiltReport(
        NibrsReportAssessment Current, IReadOnlyList<NibrsFinding> Errors, IReadOnlyList<NibrsContributingRecord> Contributing, bool AwaitsApproval);
}

/// <summary>
/// Why the preparation holds a report (D3, D5, D12, D21), in words that name no record and carry no value from the report:
/// they are stored on the item, listed and audited. The writer's refusals (D10) are held with their own words, which name
/// a segment and field, never a value, after the segment they are about (<see cref="Refused"/>), by which a reader is told
/// them (<c>NibrsHeldDetail</c>).
/// </summary>
public static class NibrsHoldReasons
{
    /// <summary>How <see cref="CheckErrors"/> begins, whatever the count.</summary>
    public const string CheckErrorsPrefix = "The NIBRS check finds ";

    public static string CheckErrors(int count) =>
        $"{CheckErrorsPrefix}{count} {(count == 1 ? "error" : "errors")} on this report: it is sent once corrected, while the agency holds reports with errors (NibrsHoldReportsWithErrors).";

    public const string AwaitsApproval =
        "The incident is waiting for a supervisor's approval: its report is sent once it is approved.";

    public const string ArrestAwaitsApproval =
        "An arrest behind this report is waiting for a supervisor's approval: the report is sent once it is approved.";

    public const string BeforeStartMonth =
        "First reported before this agency's start month: a change to it is not sent from here. Key it in the state's portal.";

    public const string RejectedUnchanged =
        "Rejected by the state in an earlier submission and unchanged since, so sending it again gets the same error. Correct it, or add it to send it as it is.";

    public const string DeletedAtState =
        "The state deleted this report and the record is reportable again (an incident referred to another agency stays reportable). Add it to report it again.";

    public const string StateCopyShapeUnknown =
        "The state holds a copy of this report that this agency did not record (056, 759), so whether it is a standalone Texas Segment 9 is unknown. Key the replacement in DPS's portal, or resolve it with the state program.";

    public const string AcceptedUnreadable =
        "What the state accepted for this report can't be read back, so whether it holds it as a standalone Texas Segment 9 is unknown. Resolve it with the state program.";

    public const string NotBuilt =
        "This report could not be built; the error is in the application log. It stays due.";

    /// <summary>The fixed reasons above, every one shown as it is but <see cref="ArrestAwaitsApproval"/>, which is about an arrestee.</summary>
    public static readonly IReadOnlySet<string> Fixed = new HashSet<string>(StringComparer.Ordinal)
    {
        AwaitsApproval, ArrestAwaitsApproval, BeforeStartMonth, RejectedUnchanged, DeletedAtState, StateCopyShapeUnknown,
        AcceptedUnreadable, NotBuilt,
    };

    /// <summary>
    /// A writer refusal as it is held: <c>"{segment}: {reason}"</c>, the segment one of <see cref="NibrsSegments"/> (the owner's
    /// answer on #644, question 3), so the reason is told to a reader by what it is about, not by its wording.
    /// </summary>
    public static string Refused(NibrsWriteRefusal refusal) => $"{refusal.Segment}{RefusalSeparator}{refusal.Reason}";

    /// <summary>
    /// The segment a held writer refusal is about (<see cref="Refused"/>), or null for a line that is not one: a fixed reason,
    /// the check's count, or a refusal held before refusals carried their segment.
    /// </summary>
    public static string? RefusalSegment(string reason)
    {
        var end = reason.IndexOf(RefusalSeparator, StringComparison.Ordinal);
        return end > 0 && reason[..end] is var segment && NibrsSegments.All.Contains(segment) ? segment : null;
    }

    private const string RefusalSeparator = ": ";
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// Records a sent item's outcome on its report's state (roadmap 1.15, D14), whether the outcome came from the clerk (PR 5b)
/// or from a response file (PR 5c), and then marks the item (<see cref="NibrsSubmission.MarkReportStateUpdated"/>), after which
/// neither a withdrawal nor removing the response undoes it.
/// <list type="bullet">
/// <item>A first report or a replacement accepted: the report as the file held it (the item's projection, read back), which
/// may be older than the record's report now, through <see cref="NibrsReportStateFactory.AcceptSent"/> for a first row and
/// <see cref="NibrsReportState.RecordSentAcceptance"/> otherwise; then the record's current report is applied
/// (<see cref="NibrsReportState.ApplyCurrent"/>), so a change made after preparing shows at once as
/// <see cref="NibrsReportStatus.ChangedSinceAcceptance"/>.</item>
/// <item>A delete the state carried out: <see cref="NibrsReportState.RecordDeletion"/>.</item>
/// <item>A first report refused as a duplicate (056, 759): the copy the state holds, keys and no projection
/// (<see cref="NibrsReportState.RecordStateCopy"/>), then the current report applied.</item>
/// <item>A zero report accepted is kept on its item: no report state.</item>
/// </list>
/// Idempotent (D16): a report state already where the outcome would put it is left as it is, and an item whose outcome has
/// reached its report state is not recorded again. The record's current report is built as the agency's, from every record
/// it draws on whoever records the outcome (system mode, D18): the clerk holds <c>nibrs.submit</c>, which acts on the
/// agency's whole submission, and nothing built here is shown to them. Every read is pinned to the submission's agency. The
/// caller saves; a first row added (<see cref="NibrsReportStateWrite.FirstRow"/>) can meet the unique index if another
/// recorded the report's first acceptance meanwhile.
/// </summary>
public static class NibrsSubmissionOutcomes
{
    /// <summary>
    /// The acceptance of a written item whose outcome is accepted or accepted with warnings: a first report or a replacement
    /// recorded as sent (D14), a delete as deleted, a zero report on its item alone.
    /// </summary>
    /// <param name="acceptedOn">The date the state accepted it (agency-local).</param>
    /// <param name="agencyToday">The agency's date now.</param>
    public static async Task<NibrsReportStateWrite> RecordAcceptanceAsync(
        IApplicationDbContext db, NibrsSubmission submission, Guid itemId, DateOnly acceptedOn, DateOnly agencyToday, Guid userId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var item = WrittenItem(submission, itemId);
        if (item.Outcome is not (NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings))
            throw new InvalidOperationException("Only an accepted item's acceptance is recorded on its report.");
        if (item.ReportStateUpdatedAtUtc is not null || item.Action == NibrsSubmissionAction.ZeroReport)
            return NibrsReportStateWrite.Unchanged;
        if (item.Action == NibrsSubmissionAction.Delete)
            return await RecordDeletionAsync(db, submission, item, acceptedOn, agencyToday, userId, nowUtc, cancellationToken);
        return await AcceptSentAsync(db, submission, item, acceptedOn, agencyToday, userId, nowUtc, cancellationToken);
    }

    /// <summary>
    /// The report half of a replacement the state now holds though the item is rejected (PR 5c, "Responses" 4: an error on the
    /// D, "not on file", and none on the report): recorded as sent (D14), then the current report applied, as an acceptance is.
    /// Only for a replacement rejected or resolved; an accepted one is <see cref="RecordAcceptanceAsync"/>'s.
    /// </summary>
    public static async Task<NibrsReportStateWrite> RecordReplacementReportAcceptedAsync(
        IApplicationDbContext db, NibrsSubmission submission, Guid itemId, DateOnly acceptedOn, DateOnly agencyToday, Guid userId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var item = WrittenItem(submission, itemId);
        if (item.Action != NibrsSubmissionAction.Replace
            || item.Outcome is not (NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved))
            throw new InvalidOperationException("Only a rejected replacement's report half is recorded apart from its outcome.");
        if (item.ReportStateUpdatedAtUtc is not null)
            return NibrsReportStateWrite.Unchanged;
        return await AcceptSentAsync(db, submission, item, acceptedOn, agencyToday, userId, nowUtc, cancellationToken);
    }

    /// <summary>The report as the file held it recorded as the state's (D14), then the record's current report applied.</summary>
    private static async Task<NibrsReportStateWrite> AcceptSentAsync(
        IApplicationDbContext db, NibrsSubmission submission, NibrsSubmissionItem item, DateOnly acceptedOn, DateOnly agencyToday, Guid userId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var sent = SentReport(item);
        var state = await FindAsync(db, submission, item, cancellationToken);
        var first = state is null;
        var changed = false;
        if (state is null)
        {
            state = new NibrsReportStateFactory().AcceptSent(
                submission.JurisdictionId, submission.AgencyId, item.SourceKind!.Value, item.SourceId!.Value, item.SourceRecordNumber!.Value, sent,
                acceptedOn, submission.StateReference, agencyToday, submission.Id, userId, nowUtc);
            db.NibrsReportStates.Add(state);
            changed = true;
        }
        else if (!HoldsAlready(state, sent))
        {
            state.RecordSentAcceptance(sent, acceptedOn, submission.StateReference, agencyToday, submission.Id, userId, nowUtc);
            changed = true;
        }

        changed |= await ApplyCurrentAsync(db, state, nowUtc, cancellationToken);
        submission.MarkReportStateUpdated(item.Id, nowUtc);
        return new NibrsReportStateWrite(changed, first);
    }

    /// <summary>
    /// A delete the state carried out: an accepted delete, or (PR 5c, "Responses" 4) a rejected replacement whose D went
    /// through while its report was refused. Nothing else: a rejected delete, or an accepted replacement (whose report the
    /// state now holds), is refused, so a slip in matching cannot record a deletion the state never made. The report state
    /// must exist: a delete names a report the state accepted (D4).
    /// </summary>
    /// <param name="deletedOn">The date the state deleted it (agency-local).</param>
    public static Task<NibrsReportStateWrite> RecordDeletionAsync(
        IApplicationDbContext db, NibrsSubmission submission, Guid itemId, DateOnly deletedOn, DateOnly agencyToday, Guid userId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var item = WrittenItem(submission, itemId);
        var accepted = item.Outcome is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings;
        var rejected = item.Outcome is NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved;
        if (!(item.Action == NibrsSubmissionAction.Delete && accepted) && !(item.Action == NibrsSubmissionAction.Replace && rejected))
            throw new InvalidOperationException("Only an accepted delete, or a rejected replacement's delete, is recorded as a deletion.");
        if (item.ReportStateUpdatedAtUtc is not null)
            return Task.FromResult(NibrsReportStateWrite.Unchanged);
        return RecordDeletionAsync(db, submission, item, deletedOn, agencyToday, userId, nowUtc, cancellationToken);
    }

    /// <summary>
    /// The copy the state holds of a first report it refused as a duplicate (056, 759; "Responses"): its keys as sent and no
    /// projection, so the report is <see cref="NibrsReportStatus.ChangedSinceAcceptance"/> and the next submission sends a D
    /// and the whole report (D4). The caller has checked the item is a rejected first report whose errors say so.
    /// </summary>
    /// <param name="receivedOn">The date the state's answer was received (agency-local).</param>
    public static async Task<NibrsReportStateWrite> RecordStateCopyAsync(
        IApplicationDbContext db, NibrsSubmission submission, Guid itemId, DateOnly receivedOn, DateOnly agencyToday, Guid userId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var item = WrittenItem(submission, itemId);
        if (item.Action != NibrsSubmissionAction.Report
            || item.Outcome is not (NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved))
            throw new InvalidOperationException("Only a rejected first report can name a copy the state holds.");
        // Rejected after the state accepted it (D15): the copy the state holds is the one this agency recorded accepted.
        if (item.RejectedAfterAcceptance)
        {
            throw new DomainException("nibrs.report.copy-on-file",
                "The state accepted this report, and this agency records its copy: replace or delete it in the next submission.");
        }
        if (item.ReportStateUpdatedAtUtc is not null)
            return NibrsReportStateWrite.Unchanged;

        var keys = SentReport(item).Keys;
        var state = await FindAsync(db, submission, item, cancellationToken);
        var first = state is null;
        bool changed;
        if (state is null)
        {
            state = new NibrsReportStateFactory().RecordStateCopy(
                submission.JurisdictionId, submission.AgencyId, item.SourceKind!.Value, item.SourceId!.Value, item.SourceRecordNumber!.Value, keys,
                receivedOn, agencyToday, submission.Id, userId, nowUtc);
            db.NibrsReportStates.Add(state);
            changed = true;
        }
        else
        {
            changed = state.RecordStateCopy(keys, receivedOn, agencyToday, submission.Id, userId, nowUtc);
        }

        changed |= await ApplyCurrentAsync(db, state, nowUtc, cancellationToken);
        submission.MarkReportStateUpdated(item.Id, nowUtc);
        return new NibrsReportStateWrite(changed, first);
    }

    /// <summary>
    /// Whether the report kept under the item's source has a row in the database now, a row hidden only by the soft-delete
    /// filter included (the unique index covers every row): after a refused save, whether another recorded its first state.
    /// </summary>
    public static Task<bool> ReportStateExistsAsync(IApplicationDbContext db, NibrsSubmission submission, Guid itemId, CancellationToken cancellationToken)
    {
        var item = WrittenItem(submission, itemId);
        var reportType = NibrsReportState.TypeOf(item.SourceKind!.Value);
        return db.NibrsReportStates.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AnyAsync(s => s.JurisdictionId == submission.JurisdictionId && s.AgencyId == submission.AgencyId
                           && s.SourceKind == item.SourceKind && s.SourceId == item.SourceId && s.ReportType == reportType, cancellationToken);
    }

    private static async Task<NibrsReportStateWrite> RecordDeletionAsync(
        IApplicationDbContext db, NibrsSubmission submission, NibrsSubmissionItem item, DateOnly deletedOn, DateOnly agencyToday, Guid userId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var state = await FindAsync(db, submission, item, cancellationToken)
                    ?? throw new DomainException("nibrs.submission.no-report-state",
                        "This agency records no copy of this report at the state, so its deletion can't be recorded on it.");
        var changed = false;
        if (state.Status != NibrsReportStatus.Deleted)
        {
            state.RecordDeletion(deletedOn, agencyToday, userId, nowUtc);
            changed = true;
        }

        submission.MarkReportStateUpdated(item.Id, nowUtc);
        return new NibrsReportStateWrite(changed, FirstRow: false);
    }

    /// <summary>
    /// The state holds this very report already (D16): accepted or changed since, with the fingerprint and keys of what was
    /// sent. A copy recorded with keys only, or a report the state deleted, does not count.
    /// </summary>
    private static bool HoldsAlready(NibrsReportState state, INibrsReport sent) =>
        state.Status != NibrsReportStatus.Deleted
        && state.AcceptedProjection.Length > 0
        && state.AcceptedProjectionVersion == sent.Version
        && string.Equals(state.AcceptedFingerprint, NibrsReportFingerprint.Of(sent), StringComparison.Ordinal)
        && state.Keys == sent.Keys;

    /// <summary>The record's report as it stands, built as the agency's (system mode), applied to the state (D14).</summary>
    private static async Task<bool> ApplyCurrentAsync(IApplicationDbContext db, NibrsReportState state, DateTime nowUtc, CancellationToken cancellationToken)
    {
        NibrsReportAssessment current;
        using (SystemAccess.Begin())
        {
            current = await NibrsReportSources.CurrentAsync(
                db, state, agencyId => AgencyNibrsSettings.GetAsync(db, agencyId, cancellationToken), cancellationToken);
        }
        return state.ApplyCurrent(current, nowUtc);
    }

    /// <summary>The report's row, tracked: one per source and report type, read inside the submission's agency.</summary>
    private static Task<NibrsReportState?> FindAsync(
        IApplicationDbContext db, NibrsSubmission submission, NibrsSubmissionItem item, CancellationToken cancellationToken)
    {
        var reportType = NibrsReportState.TypeOf(item.SourceKind!.Value);
        return db.NibrsReportStates.FirstOrDefaultAsync(
            s => s.JurisdictionId == submission.JurisdictionId && s.AgencyId == submission.AgencyId && s.SourceKind == item.SourceKind
                 && s.SourceId == item.SourceId && s.ReportType == reportType,
            cancellationToken);
    }

    /// <summary>The report as the file held it, read back from the item.</summary>
    private static INibrsReport SentReport(NibrsSubmissionItem item) =>
        item.ReadReport()
        ?? throw new DomainException("nibrs.submission.report-unreadable",
            "The report as sent can't be read back, so the state's answer can't be recorded on the record.");

    private static NibrsSubmissionItem WrittenItem(NibrsSubmission submission, Guid itemId)
    {
        var item = submission.Items.FirstOrDefault(i => i.Id == itemId)
                   ?? throw new DomainException("nibrs.submission.item-not-found", "That report is not in this submission.");
        if (item.Held)
            throw new DomainException("nibrs.submission.item-held", "That report was held out of the file, so the state has no outcome for it.");
        if (item.Action != NibrsSubmissionAction.ZeroReport && (item.SourceKind is null || item.SourceId is null || item.SourceRecordNumber is null))
            throw new InvalidOperationException("A written report names its record.");
        return item;
    }
}

/// <summary>What recording an outcome did to the report state: whether it changed, and whether it added the report's first row.</summary>
public sealed record NibrsReportStateWrite(bool Changed, bool FirstRow)
{
    public static NibrsReportStateWrite Unchanged { get; } = new(false, false);
}

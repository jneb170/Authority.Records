using System.Security.Cryptography;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One reporting month's NIBRS batch for an agency (roadmap 1.15, D1; <c>Documents/specs/1.15-nibrs-submission.md</c>, "The
/// submission and its items"): the month it reports, the format and ORI it was written with, one item per report it
/// considered, its file (<see cref="NibrsSubmissionStoredFile"/>) and the state's responses (<see cref="NibrsSubmissionResponse"/>,
/// <see cref="NibrsSubmissionResult"/>). Immutable once sent: a correction is a new submission, never an edit of a sent one.
/// Several submissions may cover one month. Created through <see cref="Factories.NibrsSubmissionFactory"/>.
/// <para>
/// Transitions: <see cref="NibrsSubmissionStatus.Preparing"/> to <see cref="NibrsSubmissionStatus.Prepared"/> or
/// <see cref="NibrsSubmissionStatus.Failed"/> (the worker); <see cref="NibrsSubmissionStatus.Prepared"/> to
/// <see cref="NibrsSubmissionStatus.Sent"/> or <see cref="NibrsSubmissionStatus.Discarded"/>; <see cref="NibrsSubmissionStatus.Sent"/>
/// to <see cref="NibrsSubmissionStatus.Withdrawn"/> (while nothing has an outcome) or, once every item it sent has an outcome,
/// <see cref="NibrsSubmissionStatus.Closed"/>; a <see cref="NibrsSubmissionStatus.Failed"/> submission is discarded or prepared
/// again. Events carry ids, the month and counts, never a value from a report.
/// </para>
/// </summary>
public sealed class NibrsSubmission : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int FirstReportingYear = 1991;
    public const int FailureReasonMaxLength = 500;
    public const int StateReferenceMaxLength = NibrsReportState.ReferenceMaxLength;
    public const int Sha256Length = 64;

    /// <summary>The most reports the clerk can add to one preparation by name (<see cref="IncludedReports"/>).</summary>
    public const int MaxIncludedReports = 1000;

    /// <summary>An item the request names that is not in the submission: a 404 over HTTP, as a child the route names under its parent.</summary>
    public const string ItemNotFoundCode = "nibrs.submission.item-not-found";

    /// <summary>D17's refusal for a prepared submission whose file was downloaded: it may be at the state.</summary>
    public static DomainException UnsentFileDownloaded() => new("nibrs.submission.unsent-file-downloaded",
        "This submission's file was downloaded, so it may be at the state. Record it as sent, or discard it confirming it was not uploaded.");

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The month the file reports (D2), not the month it is written in.</summary>
    public int ReportingYear { get; private set; }
    public int ReportingMonth { get; private set; }

    /// <summary>The agency's running number of its submissions, shown with the month ("November 2026, submission 2").</summary>
    public int Sequence { get; private set; }

    /// <summary>The file format, from the state profile when prepared (D7; <c>StateProfile.NibrsSubmissionFormat</c>).</summary>
    public NibrsSubmissionFormat Format { get; private set; }

    /// <summary>DE 1 when prepared: every line of the file carries it (one ORI per file, 059).</summary>
    public string Ori { get; private set; } = string.Empty;

    /// <summary>
    /// The file carries Administrative Segments in the 0088 form, with DE 2A (D8): the setting <c>NibrsReportsCargoTheft</c>
    /// Yes when prepared, and some Group A report (a first report, a replacement or a delete, each with a Level 1 line)
    /// written. A file of Group B reports or a zero report alone has no Level 1, so binds nothing. Once a sent submission
    /// used 0088 the agency can no longer set it to No (errors 178, 284, 584). A standalone Segment 9 counts as a Group A
    /// report here, which errs on the side of keeping the long form.
    /// </summary>
    public bool ReportsCargoTheft { get; private set; }

    public NibrsSubmissionStatus Status { get; private set; }

    /// <summary>The clerk asked for a zero report (D20).</summary>
    public bool ZeroReportRequested { get; private set; }

    /// <summary>
    /// The reports the clerk added by name (D3 (f), <c>Include</c>), in <see cref="NibrsReportSource.Join"/>'s form; null when
    /// none. Kept with the request, so a run after a crash builds the same items (owner ruling 2 on #634).
    /// </summary>
    public string? IncludedReports { get; private set; }

    /// <summary>The earlier submission whose rejected items the clerk added (D3 (f), <c>IncludeRejectedFrom</c>); null when none.</summary>
    public Guid? IncludeRejectedFrom { get; private set; }

    /// <summary>Who asked for the preparation (or the last preparation again).</summary>
    public Guid PreparedByUserId { get; private set; }

    /// <summary>When the worker finished building it; null while it is preparing or when it failed.</summary>
    public DateTime? PreparedAtUtc { get; private set; }

    /// <summary>Why the build failed, in words that name no record.</summary>
    public string? FailureReason { get; private set; }

    /// <summary>The SHA-256 (hex) and line count of its file; null and 0 when nothing was written (every report held).</summary>
    public string? FileSha256 { get; private set; }
    public int FileLineCount { get; private set; }

    /// <summary>The first download of its file (D17): a downloaded file may be at the state though nobody recorded it.</summary>
    public DateTime? FileDownloadedAtUtc { get; private set; }

    /// <summary>The agency-local date it was sent, as recorded, and the state's batch reference, if any.</summary>
    public DateOnly? SentOn { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public Guid? SentByUserId { get; private set; }
    public string? StateReference { get; private set; }

    public DateTime? DiscardedAtUtc { get; private set; }
    public Guid? DiscardedByUserId { get; private set; }
    public DateTime? WithdrawnAtUtc { get; private set; }
    public Guid? WithdrawnByUserId { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>The responses loaded and not removed.</summary>
    public int ResponseCount { get; private set; }

    /// <summary>
    /// How many times its items changed. Every change to an item moves it, so the submission's row, and its concurrency
    /// token, changes with each one: an item is an owned row, whose change alone would not.
    /// </summary>
    public int ItemChanges { get; private set; }

    /// <summary>Written items by action: first reports, replacements and deletes.</summary>
    public int NewReportCount { get; private set; }
    public int ReplacementCount { get; private set; }
    public int DeleteCount { get; private set; }

    /// <summary>Items held out of the file (D5, D10).</summary>
    public int HeldCount { get; private set; }

    /// <summary>Written items by outcome; rejected includes those the clerk marked resolved (D15).</summary>
    public int AcceptedCount { get; private set; }
    public int AcceptedWithWarningsCount { get; private set; }
    public int RejectedCount { get; private set; }
    public int PendingCount { get; private set; }

    private readonly List<NibrsSubmissionItem> _items = [];
    public IReadOnlyList<NibrsSubmissionItem> Items => _items.AsReadOnly();

    /// <summary>The first and last day of the reporting month.</summary>
    public DateOnly ReportingMonthStart => new(ReportingYear, ReportingMonth, 1);
    public DateOnly ReportingMonthEnd => ReportingMonthStart.AddMonths(1).AddDays(-1);

    /// <summary>Whether a file was written (some report was not held).</summary>
    public bool HasFile => FileSha256 is not null;

    /// <summary><see cref="IncludedReports"/> read back.</summary>
    public IReadOnlyList<NibrsReportSource> IncludedReportList => NibrsReportSource.Split(IncludedReports);

    private NibrsSubmission() { } // EF Core materialization: must not raise events.

    internal NibrsSubmission(
        Guid jurisdictionId, Guid agencyId, int reportingYear, int reportingMonth, int sequence, NibrsSubmissionFormat format, string ori,
        bool reportsCargoTheft, bool zeroReportRequested, Guid userId, IReadOnlyCollection<NibrsReportSource>? include = null,
        Guid? includeRejectedFrom = null)
    {
        var included = (include ?? []).Distinct().ToList();
        if (included.Any(s => s is null || s.Id == Guid.Empty || !Enum.IsDefined(s.Kind)))
            throw new ArgumentException("A report added is named by its record: kind and id.", nameof(include));
        if (included.Count > MaxIncludedReports)
            throw new DomainException("nibrs.submission.too-many-included", $"At most {MaxIncludedReports} reports can be added to one preparation by name.");
        if (includeRejectedFrom == Guid.Empty)
            throw new ArgumentException("The submission whose rejected items are added is named by its id.", nameof(includeRejectedFrom));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        ReportingYear = reportingYear;
        ReportingMonth = reportingMonth;
        Sequence = sequence;
        Format = format;
        Ori = ori;
        ReportsCargoTheft = reportsCargoTheft;
        ZeroReportRequested = zeroReportRequested;
        IncludedReports = included.Count == 0 ? null : NibrsReportSource.Join(included);
        IncludeRejectedFrom = includeRejectedFrom;
        PreparedByUserId = userId;
        Status = NibrsSubmissionStatus.Preparing;
        AddDomainEvent(new NibrsSubmissionRequestedDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, ZeroReportRequested, userId));
    }

    /// <summary>
    /// Adds the item for one report the preparation considered (D3 to D5), with its lines in the file when it is written.
    /// Only while <see cref="NibrsSubmissionStatus.Preparing"/>; a report appears once per submission.
    /// </summary>
    public NibrsSubmissionItem AddItem(NibrsSubmissionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        EnsureStatus(NibrsSubmissionStatus.Preparing, "Items are added only while the submission is being prepared.");
        if (entry.Action == NibrsSubmissionAction.ZeroReport)
        {
            if (_items.Any(i => i.Action == NibrsSubmissionAction.ZeroReport))
                throw new ArgumentException("A submission holds one zero report at most.", nameof(entry));
        }
        else if (entry.SourceKind is { } kind && entry.SourceId is { } id
                 && _items.Any(i => i.SourceKind == kind && i.SourceId == id))
        {
            throw new ArgumentException("A report appears once in a submission.", nameof(entry));
        }

        var item = new NibrsSubmissionItem(this, entry);
        _items.Add(item);
        ItemChanges++;
        return item;
    }

    /// <summary>
    /// Starts the build again from nothing (D18: a submission found preparing at start-up, after a crash): its items go.
    /// </summary>
    public void RestartPreparation()
    {
        EnsureStatus(NibrsSubmissionStatus.Preparing, "Only a submission being prepared is rebuilt.");
        _items.Clear();
        ItemChanges++;
        Recount();
    }

    /// <summary>
    /// The worker finished (D18): every item is recorded and the file, when any report was written, is given here. Returns
    /// the file's stored row, or null when every item is held (nothing to send). The written items' lines must lie in the
    /// file and not overlap, and a held item has none.
    /// </summary>
    public NibrsSubmissionStoredFile? MarkPrepared(NibrsSubmissionFileContent? file, DateTime nowUtc)
    {
        EnsureStatus(NibrsSubmissionStatus.Preparing, "Only a submission being prepared can be marked prepared.");
        var written = _items.Where(i => !i.Held).ToList();
        if (written.Count > 0 && file is null)
            throw new ArgumentException("Reports were written, so the submission needs its file.", nameof(file));
        if (written.Count == 0 && file is not null)
            throw new ArgumentException("Every report is held, so no file is written.", nameof(file));

        NibrsSubmissionStoredFile? stored = null;
        if (file is not null)
        {
            EnsureLinesFit(written, file.LineCount);
            stored = new NibrsSubmissionStoredFile(this, file, nowUtc);
            FileSha256 = stored.Sha256;
            FileLineCount = file.LineCount;
        }

        Status = NibrsSubmissionStatus.Prepared;
        PreparedAtUtc = nowUtc;
        FailureReason = null;
        if (!written.Any(i => i.ReportType == NibrsReportType.GroupAIncident))
            ReportsCargoTheft = false;
        Recount();
        AddDomainEvent(new NibrsSubmissionPreparedDomainEvent(
            Id, ReportingYear, ReportingMonth, Sequence, NewReportCount, ReplacementCount, DeleteCount, HeldCount, FileLineCount));
        return stored;
    }

    /// <summary>The build failed (D18): the reason names no record. Its items go; it is discarded or prepared again.</summary>
    public void MarkFailed(string reason, DateTime nowUtc)
    {
        EnsureStatus(NibrsSubmissionStatus.Preparing, "Only a submission being prepared can fail.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A failure says why.", nameof(reason));
        var trimmed = reason.Trim();
        Status = NibrsSubmissionStatus.Failed;
        FailureReason = trimmed.Length <= FailureReasonMaxLength ? trimmed : trimmed[..(FailureReasonMaxLength - 1)] + "…";
        PreparedAtUtc = null;
        _items.Clear();
        Recount();
        AddDomainEvent(new NibrsSubmissionFailedDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, FailureReason));
    }

    /// <summary>
    /// A failed submission is prepared again, by <paramref name="userId"/>: it goes back to preparing, empty. The caller
    /// first checks that the agency has no other unsent submission (D17), which the filtered unique index refuses otherwise.
    /// </summary>
    public void PrepareAgain(Guid userId)
    {
        EnsureStatus(NibrsSubmissionStatus.Failed, "Only a failed submission is prepared again.");
        if (userId == Guid.Empty)
            throw new ArgumentException("A submission is prepared by a user.", nameof(userId));
        Status = NibrsSubmissionStatus.Preparing;
        FailureReason = null;
        PreparedByUserId = userId;
        AddDomainEvent(new NibrsSubmissionRequestedDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, ZeroReportRequested, userId));
    }

    /// <summary>
    /// Discards a prepared or failed submission, which was never sent (D17). A prepared one whose file was downloaded may be
    /// at the state though nobody recorded it, so it is discarded only when the clerk confirms it was not uploaded
    /// (<paramref name="confirmedNotUploaded"/>); otherwise it is recorded as sent.
    /// </summary>
    public void Discard(Guid userId, bool confirmedNotUploaded, DateTime nowUtc)
    {
        if (Status is not (NibrsSubmissionStatus.Prepared or NibrsSubmissionStatus.Failed))
            throw StatusRefusal("Only a prepared or failed submission, never sent, can be discarded.");
        if (Status == NibrsSubmissionStatus.Prepared && FileDownloadedAtUtc is not null && !confirmedNotUploaded)
        {
            throw UnsentFileDownloaded();
        }

        var downloaded = FileDownloadedAtUtc is not null;
        Status = NibrsSubmissionStatus.Discarded;
        DiscardedAtUtc = nowUtc;
        DiscardedByUserId = userId;
        AddDomainEvent(new NibrsSubmissionDiscardedDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, downloaded, userId));
    }

    /// <summary>Records a download of the file (D17): the first one only. Returns whether it was the first.</summary>
    public bool RecordFileDownloaded(DateTime nowUtc)
    {
        if (!HasFile)
            throw new DomainException("nibrs.submission.no-file", "This submission has no file: every report in it is held.");
        if (Status is NibrsSubmissionStatus.Preparing or NibrsSubmissionStatus.Failed or NibrsSubmissionStatus.Discarded)
            throw StatusRefusal("Only a prepared or sent submission's file can be downloaded.");
        if (FileDownloadedAtUtc is not null)
            return false;
        FileDownloadedAtUtc = nowUtc;
        return true;
    }

    /// <summary>
    /// Records that the clerk sent the file to the state program (D13): on <paramref name="sentOn"/> (agency-local, not after
    /// today nor before the reporting month), with the state's batch reference if any. Every written item waits for its
    /// outcome; the submission can no longer change.
    /// </summary>
    public void RecordSent(DateOnly sentOn, DateOnly agencyToday, string? reference, Guid userId, DateTime nowUtc)
    {
        EnsureStatus(NibrsSubmissionStatus.Prepared, "Only a prepared submission can be recorded as sent.");
        if (!HasFile)
            throw new DomainException("nibrs.submission.nothing-to-send", "Every report in this submission is held, so there is nothing to send.");
        if (sentOn > agencyToday)
            throw new DomainException("nibrs.submission.sent-future", "The date the file was sent can't be after today.");
        if (sentOn < ReportingMonthStart)
            throw new DomainException("nibrs.submission.sent-before-month", "The date the file was sent can't be before the month it reports.");
        // Nor before it was prepared: the earliest local date of that instant anywhere (UTC-12), as the domain has no
        // agency clock; the handler may hold it to the agency's own date.
        if (PreparedAtUtc is { } prepared && sentOn < DateOnly.FromDateTime(prepared.AddHours(-12)))
            throw new DomainException("nibrs.submission.sent-before-prepared", "The date the file was sent can't be before it was prepared.");
        var trimmed = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (trimmed is { Length: > StateReferenceMaxLength })
            throw new DomainException("nibrs.submission.reference-too-long", $"The state's reference is at most {StateReferenceMaxLength} characters.");

        foreach (var item in _items.Where(i => !i.Held))
            item.Send();
        ItemChanges++;

        Status = NibrsSubmissionStatus.Sent;
        SentOn = sentOn;
        SentAtUtc = nowUtc;
        SentByUserId = userId;
        StateReference = trimmed;
        Recount();
        AddDomainEvent(new NibrsSubmissionSentDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, sentOn, trimmed, PendingCount, userId));
    }

    /// <summary>
    /// The state never received or processed the sent file (D16): withdrawn while no response is loaded and no outcome has
    /// reached a report state (an outcome the clerk recorded by hand and nothing more goes with it). Its written items become
    /// <see cref="NibrsSubmissionOutcome.Withdrawn"/> and their reports are due again.
    /// </summary>
    public void Withdraw(Guid userId, DateTime nowUtc)
    {
        EnsureStatus(NibrsSubmissionStatus.Sent, "Only a sent submission can be withdrawn.");
        if (ResponseCount > 0 || _items.Any(i => i.ReportStateUpdatedAtUtc is not null))
        {
            throw new DomainException("nibrs.submission.has-outcomes",
                "The state answered this submission, or an outcome is recorded on a report, so it can't be withdrawn. Remove a response loaded by mistake first.");
        }

        var withdrawn = 0;
        foreach (var item in _items.Where(i => !i.Held))
        {
            item.Withdraw(nowUtc);
            withdrawn++;
        }
        ItemChanges++;

        Status = NibrsSubmissionStatus.Withdrawn;
        WithdrawnAtUtc = nowUtc;
        WithdrawnByUserId = userId;
        Recount();
        AddDomainEvent(new NibrsSubmissionWithdrawnDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, withdrawn, userId));
    }

    /// <summary>
    /// Keeps a response file the state returned for this submission (D24), with what its reader made of it. For a sent or
    /// closed submission (a later FBI error can follow the state's acceptance, D15).
    /// </summary>
    public NibrsSubmissionResponse RecordResponse(
        NibrsSubmissionFileContent content, NibrsSubmissionResponseKind kind, bool hasEndingRecord, int matched, int unmatched,
        Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(content);
        EnsureAnswerable();
        ArgumentOutOfRangeException.ThrowIfNegative(matched);
        ArgumentOutOfRangeException.ThrowIfNegative(unmatched);

        ResponseCount++;
        var response = new NibrsSubmissionResponse(this, ResponseCount, content, kind, hasEndingRecord, matched, unmatched, userId, nowUtc);
        AddDomainEvent(new NibrsSubmissionResponseLoadedDomainEvent(
            Id, ReportingYear, ReportingMonth, Sequence, response.Id, kind, hasEndingRecord, matched, unmatched, userId));
        return response;
    }

    /// <summary>
    /// Removes a response loaded against the wrong expectation, while none of its outcomes has reached a report state: the
    /// outcomes it set go back to pending, and a rejection it made of a report already accepted (D15) gives the acceptance
    /// back, which a rejection never reaching the report state allows (the caller removes its result lines). An acceptance
    /// it set that a rejection recorded by hand has since replaced is dropped with it, unless that acceptance reached the
    /// report state. Responses are removed latest first: a later response may have repeated or replaced an outcome this one
    /// set, which removing this one first would lose. A closed submission whose items go back to pending opens again.
    /// </summary>
    public void RemoveResponse(NibrsSubmissionResponse response, Guid userId, DateTime nowUtc)
    {
        EnsureOwnResponse(response);
        EnsureAnswerable();

        if (response.Sequence != ResponseCount)
        {
            throw new DomainException("nibrs.submission.response-not-latest",
                "Responses are removed latest first: remove the responses loaded after this one before it.");
        }
        var set = _items.Where(i => i.OutcomeResponseId == response.Id).ToList();
        // An acceptance from this response that a rejection recorded by hand replaced since (D15).
        var replaced = _items.Where(i => i.PriorOutcomeResponseId == response.Id).ToList();
        if (set.Any(i => !i.RestoresPriorOutcome && i.ReportStateUpdatedAtUtc is not null)
            || replaced.Any(i => i.ReportStateUpdatedAtUtc is not null))
        {
            throw new DomainException("nibrs.submission.response-reached-reports",
                "Outcomes from this response are already recorded on the reports, so it can't be removed.");
        }

        var reopened = 0;
        var restored = 0;
        foreach (var item in set)
        {
            if (item.RestoresPriorOutcome)
            {
                item.RestorePriorOutcome();
                restored++;
            }
            else
            {
                item.ResetOutcome();
                reopened++;
            }
        }
        foreach (var item in replaced)
            item.DropPriorOutcome();
        ItemChanges++;
        response.MarkRemoved(userId, nowUtc);
        ResponseCount--;
        if (Status == NibrsSubmissionStatus.Closed && reopened > 0)
        {
            Status = NibrsSubmissionStatus.Sent;
            ClosedAtUtc = null;
        }
        Recount();
        AddDomainEvent(new NibrsSubmissionResponseRemovedDomainEvent(Id, ReportingYear, ReportingMonth, Sequence, response.Id, reopened, restored, userId));
    }

    /// <summary>
    /// Records one written item's outcome (D13 to D15), from one of this submission's responses not removed
    /// (<paramref name="response"/>), or by the clerk (none). A pending item takes any of accepted, accepted with warnings or
    /// rejected; an accepted item can still be rejected (an FBI error the state passes on after accepting it, D15), keeping
    /// the acceptance to give back if that response is removed. The same outcome again changes nothing. Once every written
    /// item has an outcome the submission closes.
    /// </summary>
    /// <returns>Whether anything changed.</returns>
    public bool RecordOutcome(Guid itemId, NibrsSubmissionOutcome outcome, NibrsSubmissionResponse? response, DateTime nowUtc)
    {
        if (outcome is not (NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings or NibrsSubmissionOutcome.Rejected))
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "An outcome is accepted, accepted with warnings or rejected.");
        if (response is not null)
            EnsureOwnResponse(response);
        var source = response is null ? NibrsOutcomeSource.Clerk : NibrsOutcomeSource.Response;
        EnsureAnswerable();
        var item = WrittenItem(itemId);

        var previous = item.Outcome;
        // A rejection the clerk resolved is still a rejection: another error on it changes nothing.
        if (previous == outcome || (previous == NibrsSubmissionOutcome.Resolved && outcome == NibrsSubmissionOutcome.Rejected))
            return false;
        var afterAcceptance = previous is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings;
        var allowed = previous == NibrsSubmissionOutcome.Pending || (afterAcceptance && outcome == NibrsSubmissionOutcome.Rejected);
        if (!allowed)
        {
            throw new DomainException("nibrs.submission.outcome-recorded",
                $"This report's outcome is already recorded ({Describe(previous)}).");
        }

        item.SetOutcome(outcome, source, response?.Id, rejectedAfterAcceptance: afterAcceptance, nowUtc);
        ItemChanges++;
        AddDomainEvent(new NibrsSubmissionItemOutcomeDomainEvent(
            Id, ReportingYear, ReportingMonth, Sequence, item.Id, item.SourceKind, item.SourceId, item.SourceRecordNumber,
            item.Action, previous, outcome, source));
        Recount();
        CloseWhenAnswered(nowUtc);
        return true;
    }

    /// <summary>
    /// A rejection that needed no change, marked resolved by the clerk (D15). The item keeps the response the rejection came
    /// from, so removing that response (loaded by mistake) still puts the item back to pending.
    /// </summary>
    public void ResolveRejection(Guid itemId, DateTime nowUtc)
    {
        EnsureAnswerable();
        var item = WrittenItem(itemId);
        if (item.Outcome != NibrsSubmissionOutcome.Rejected)
            throw new DomainException("nibrs.submission.not-rejected", "Only a rejected report is marked resolved.");
        item.SetOutcome(NibrsSubmissionOutcome.Resolved, NibrsOutcomeSource.Clerk, item.OutcomeResponseId, item.RejectedAfterAcceptance, nowUtc);
        ItemChanges++;
        AddDomainEvent(new NibrsSubmissionItemOutcomeDomainEvent(
            Id, ReportingYear, ReportingMonth, Sequence, item.Id, item.SourceKind, item.SourceId, item.SourceRecordNumber,
            item.Action, NibrsSubmissionOutcome.Rejected, NibrsSubmissionOutcome.Resolved, NibrsOutcomeSource.Clerk));
        Recount();
    }

    /// <summary>
    /// Notes that the item's outcome was recorded on its report's state (D14: an acceptance, a deletion or a copy the state
    /// holds), after which neither the submission can be withdrawn nor the response that set it removed.
    /// </summary>
    public void MarkReportStateUpdated(Guid itemId, DateTime nowUtc)
    {
        EnsureAnswerable();
        if (WrittenItem(itemId).MarkReportStateUpdated(nowUtc))
            ItemChanges++;
    }

    private void CloseWhenAnswered(DateTime nowUtc)
    {
        if (Status != NibrsSubmissionStatus.Sent || PendingCount > 0)
            return;
        Status = NibrsSubmissionStatus.Closed;
        ClosedAtUtc = nowUtc;
        AddDomainEvent(new NibrsSubmissionClosedDomainEvent(
            Id, ReportingYear, ReportingMonth, Sequence, AcceptedCount, AcceptedWithWarningsCount, RejectedCount));
    }

    private void EnsureOwnResponse(NibrsSubmissionResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.SubmissionId != Id)
            throw new ArgumentException("The response belongs to another submission.", nameof(response));
        if (response.RemovedAtUtc is not null)
            throw new DomainException("nibrs.submission.response-removed", "This response is removed.");
    }

    private NibrsSubmissionItem WrittenItem(Guid itemId)
    {
        var item = _items.FirstOrDefault(i => i.Id == itemId)
                   ?? throw new DomainException(ItemNotFoundCode, "That report is not in this submission.");
        if (item.Held)
            throw new DomainException("nibrs.submission.item-held", "That report was held out of the file, so the state has no outcome for it.");
        return item;
    }

    private void EnsureAnswerable()
    {
        if (Status is not (NibrsSubmissionStatus.Sent or NibrsSubmissionStatus.Closed))
            throw StatusRefusal("Only a sent submission has responses and outcomes.");
    }

    private void EnsureStatus(NibrsSubmissionStatus expected, string message)
    {
        if (Status != expected)
            throw StatusRefusal(message);
    }

    private DomainException StatusRefusal(string message) =>
        new("nibrs.submission.wrong-status", $"{message} This submission is {Describe(Status)}.");

    private static void EnsureLinesFit(IReadOnlyList<NibrsSubmissionItem> written, int lineCount)
    {
        if (lineCount < 1)
            throw new ArgumentOutOfRangeException(nameof(lineCount), "A file holds at least one line.");
        var ranges = new List<(int First, int Last)>();
        foreach (var item in written)
        {
            if (item.DeleteLine is { } d)
                ranges.Add((d, d));
            if (item.FirstLine is { } first && item.LastLine is { } last)
                ranges.Add((first, last));
        }
        var ordered = ranges.OrderBy(r => r.First).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].First < 1 || ordered[i].Last > lineCount)
                throw new ArgumentException($"An item's lines ({ordered[i].First} to {ordered[i].Last}) are outside the file's {lineCount} lines.");
            if (i > 0 && ordered[i].First <= ordered[i - 1].Last)
                throw new ArgumentException("Two items share a line of the file.");
        }
    }

    private void Recount()
    {
        var written = _items.Where(i => !i.Held).ToList();
        NewReportCount = written.Count(i => i.Action == NibrsSubmissionAction.Report);
        ReplacementCount = written.Count(i => i.Action == NibrsSubmissionAction.Replace);
        DeleteCount = written.Count(i => i.Action == NibrsSubmissionAction.Delete);
        HeldCount = _items.Count - written.Count;
        AcceptedCount = written.Count(i => i.Outcome == NibrsSubmissionOutcome.Accepted);
        AcceptedWithWarningsCount = written.Count(i => i.Outcome == NibrsSubmissionOutcome.AcceptedWithWarnings);
        RejectedCount = written.Count(i => i.Outcome is NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved);
        PendingCount = written.Count(i => i.Outcome == NibrsSubmissionOutcome.Pending);
    }

    private static string Describe(NibrsSubmissionStatus status) => status switch
    {
        NibrsSubmissionStatus.Preparing => "being prepared",
        NibrsSubmissionStatus.Prepared => "prepared",
        NibrsSubmissionStatus.Failed => "failed",
        NibrsSubmissionStatus.Discarded => "discarded",
        NibrsSubmissionStatus.Sent => "sent",
        NibrsSubmissionStatus.Withdrawn => "withdrawn",
        NibrsSubmissionStatus.Closed => "closed",
        _ => status.ToString(),
    };

    private static string Describe(NibrsSubmissionOutcome outcome) => outcome switch
    {
        NibrsSubmissionOutcome.AcceptedWithWarnings => "accepted with warnings",
        _ => outcome.ToString().ToLowerInvariant(),
    };

    internal static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));
}

/// <summary>
/// One report a submission considered (roadmap 1.15, "The submission and its items"), part of the submission: what it does
/// with the report, why it is held, the report as written (never returned by a query), the keys a delete names, its lines in
/// the file and the state's outcome.
/// </summary>
public sealed class NibrsSubmissionItem
{
    public const int HoldReasonsMaxLength = 2000;
    public const int MaxHeldRules = 20;
    public const int HeldRulesMaxLength = 250;
    public const int RuleMaxLength = 10;

    public Guid Id { get; private set; }
    public Guid SubmissionId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>As <see cref="NibrsReportState"/> names a report; null for the zero report.</summary>
    public NibrsReportSourceKind? SourceKind { get; private set; }
    public Guid? SourceId { get; private set; }
    public long? SourceRecordNumber { get; private set; }
    public NibrsReportType? ReportType { get; private set; }

    public NibrsSubmissionAction Action { get; private set; }

    /// <summary>Kept out of the file (D5, D10): the reasons, one per line, and the check's error numbers (up to 20, with the count).</summary>
    public bool Held { get; private set; }
    public string? HoldReasons { get; private set; }
    public string? HeldRules { get; private set; }
    public int HeldRuleCount { get; private set; }

    /// <summary>
    /// The report as written (<see cref="NibrsReportJson"/>) for a first report and a replacement, with its version and
    /// fingerprint: read back only to record acceptance and to name changed segments, never returned by a query.
    /// </summary>
    public string? Projection { get; private set; }
    public int? ProjectionVersion { get; private set; }
    public string? Fingerprint { get; private set; }

    /// <summary>DE 2 or DE 41 of the report as written: a response line names its report by it.</summary>
    public string? ReportNumber { get; private set; }

    /// <summary>The arrests and citations behind the report's arrestees (<see cref="NibrsContributingRecord.Join"/>): the download's audit names them (D23).</summary>
    public string? ContributingRecords { get; private set; }

    /// <summary>The accepted keys a D names, for a replacement and a delete (D4).</summary>
    public string? DeleteOri { get; private set; }
    public string? DeleteNumber { get; private set; }
    public DateOnly? DeleteDate { get; private set; }

    /// <summary>Its records' physical numbers in the file, which the EDS's Submission Record Number names; a replacement's D line apart.</summary>
    public int? FirstLine { get; private set; }
    public int? LastLine { get; private set; }
    public int? DeleteLine { get; private set; }

    public NibrsSubmissionOutcome Outcome { get; private set; }
    public DateTime? OutcomeAtUtc { get; private set; }
    public NibrsOutcomeSource? OutcomeSource { get; private set; }

    /// <summary>The response that set the outcome: removing that response puts the item back to pending.</summary>
    public Guid? OutcomeResponseId { get; private set; }

    /// <summary>Rejected by an error the state passed on after accepting the report (D15): the report state stays accepted.</summary>
    public bool RejectedAfterAcceptance { get; private set; }

    /// <summary>
    /// For a rejection after acceptance (D15), the acceptance it replaced: given back if the response that rejected it is
    /// removed, since the rejection never reached the report state.
    /// </summary>
    public NibrsSubmissionOutcome? PriorOutcome { get; private set; }
    public NibrsOutcomeSource? PriorOutcomeSource { get; private set; }
    public Guid? PriorOutcomeResponseId { get; private set; }
    public DateTime? PriorOutcomeAtUtc { get; private set; }

    /// <summary>When the outcome was recorded on the report's state (D14), after which it can't be undone here.</summary>
    public DateTime? ReportStateUpdatedAtUtc { get; private set; }

    private NibrsSubmissionItem() { } // EF Core materialization

    internal NibrsSubmissionItem(NibrsSubmission submission, NibrsSubmissionEntry entry)
    {
        Id = Guid.NewGuid();
        SubmissionId = submission.Id;
        JurisdictionId = submission.JurisdictionId;
        AgencyId = submission.AgencyId;
        Action = entry.Action;
        Outcome = NibrsSubmissionOutcome.None;

        var reasons = entry.HoldReasons.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct().ToList();
        Held = reasons.Count > 0;
        if (Held)
        {
            var joined = string.Join('\n', reasons);
            HoldReasons = joined.Length <= HoldReasonsMaxLength ? joined : joined[..(HoldReasonsMaxLength - 1)] + "…";
            var rules = entry.HeldRules.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct().ToList();
            if (rules.Any(r => r.Length > RuleMaxLength || r.Contains(' ')))
                throw new ArgumentException("A rule is an error number, such as 101 or T-840.", nameof(entry));
            HeldRuleCount = rules.Count;
            HeldRules = rules.Count == 0 ? null : string.Join(' ', rules.Take(MaxHeldRules));
        }
        else if (entry.HeldRules.Count > 0)
        {
            throw new ArgumentException("Only a held report carries the rules that held it.", nameof(entry));
        }

        if (entry.Action == NibrsSubmissionAction.ZeroReport)
        {
            if (entry.SourceKind is not null || entry.SourceId is not null || entry.Report is not null || entry.DeleteKeys is not null)
                throw new ArgumentException("A zero report names no record.", nameof(entry));
            if (entry.ContributingRecords.Count > 0)
                throw new ArgumentException("A zero report draws on no record.", nameof(entry));
            if (Held)
                throw new ArgumentException("A zero report is written or refused, never held.", nameof(entry));
            SetLines(entry, needsReport: true, needsDelete: false);
            return;
        }

        if (entry.SourceKind is not { } kind || entry.SourceId is not { } sourceId || sourceId == Guid.Empty || entry.SourceRecordNumber is not { } number)
            throw new ArgumentException("A report names its record: kind, id and record number.", nameof(entry));
        SourceKind = kind;
        SourceId = sourceId;
        SourceRecordNumber = number;
        ReportType = NibrsReportState.TypeOf(kind);

        var contributing = entry.ContributingRecords.ToList();
        if (contributing.Any(c => c.Kind == NibrsReportSourceKind.Incident || c.Id == Guid.Empty))
            throw new ArgumentException("A report's contributing records are arrests and citations.", nameof(entry));
        ContributingRecords = contributing.Count == 0 ? null : NibrsContributingRecord.Join(contributing);

        if (entry.Action is NibrsSubmissionAction.Report or NibrsSubmissionAction.Replace)
        {
            if (entry.Report is { } report)
            {
                if (report.ReportType != ReportType)
                    throw new ArgumentException($"A {kind} carries a {ReportType} report, not a {report.ReportType} report.", nameof(entry));
                Projection = NibrsReportJson.Serialize(report);
                ProjectionVersion = report.Version;
                Fingerprint = NibrsReportFingerprint.Of(report);
                ReportNumber = report.Keys.Number;
                if (ReportNumber.Length > NibrsReportState.NumberMaxLength)
                    throw new ArgumentException("The report's number is longer than any report can carry.", nameof(entry));
            }
            else if (!Held)
            {
                throw new ArgumentException("A report written to the file is kept as written.", nameof(entry));
            }
        }
        else if (entry.Report is not null)
        {
            throw new ArgumentException("A delete carries the accepted keys, not a report.", nameof(entry));
        }

        if (entry.Action is NibrsSubmissionAction.Replace or NibrsSubmissionAction.Delete)
        {
            if (entry.DeleteKeys is not { } keys || string.IsNullOrWhiteSpace(keys.Number))
                throw new ArgumentException("A delete names the report by the keys the state accepted (D4).", nameof(entry));
            if (keys.Number.Length > NibrsReportState.NumberMaxLength || keys.Ori is { Length: > 9 })
                throw new ArgumentException("The accepted keys are longer than any report carries.", nameof(entry));
            DeleteOri = keys.Ori;
            DeleteNumber = keys.Number;
            DeleteDate = keys.Date;
        }
        else if (entry.DeleteKeys is not null)
        {
            throw new ArgumentException("Only a replacement or a delete names accepted keys.", nameof(entry));
        }

        SetLines(entry,
            needsReport: entry.Action is NibrsSubmissionAction.Report or NibrsSubmissionAction.Replace,
            needsDelete: entry.Action is NibrsSubmissionAction.Replace or NibrsSubmissionAction.Delete);
    }

    private void SetLines(NibrsSubmissionEntry entry, bool needsReport, bool needsDelete)
    {
        if (Held)
        {
            if (entry.FirstLine is not null || entry.LastLine is not null || entry.DeleteLine is not null)
                throw new ArgumentException("A held report has no line in the file.", nameof(entry));
            return;
        }

        if (needsReport)
        {
            if (entry.FirstLine is not { } first || entry.LastLine is not { } last || first < 1 || last < first)
                throw new ArgumentException("A written report names its first and last line in the file.", nameof(entry));
            FirstLine = first;
            LastLine = last;
        }
        else if (entry.FirstLine is not null || entry.LastLine is not null)
        {
            throw new ArgumentException("A delete's only line is its D line.", nameof(entry));
        }

        if (needsDelete)
        {
            if (entry.DeleteLine is not { } d || d < 1)
                throw new ArgumentException("A replacement or delete names its D line in the file.", nameof(entry));
            if (FirstLine is { } f && d >= f)
                throw new ArgumentException("A replacement's D comes before its report (D4, D11).", nameof(entry));
            DeleteLine = d;
        }
        else if (entry.DeleteLine is not null)
        {
            throw new ArgumentException("Only a replacement or a delete has a D line.", nameof(entry));
        }
    }

    /// <summary>The rules that held it, as listed (<see cref="HeldRules"/>).</summary>
    public IReadOnlyList<string> HeldRuleList => HeldRules?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>The arrests and citations behind its arrestees.</summary>
    public IReadOnlyList<NibrsContributingRecord> ContributingRecordList => NibrsContributingRecord.Split(ContributingRecords);

    /// <summary>The report as written, read back; null for a delete, a zero report, or a held report never built.</summary>
    public INibrsReport? ReadReport() => Projection is null ? null : NibrsReportJson.TryRead(Projection);

    internal void Send() => Outcome = NibrsSubmissionOutcome.Pending;

    internal void Withdraw(DateTime nowUtc)
    {
        Outcome = NibrsSubmissionOutcome.Withdrawn;
        OutcomeAtUtc = nowUtc;
        OutcomeSource = NibrsOutcomeSource.Clerk;
        OutcomeResponseId = null;
        RejectedAfterAcceptance = false;
        ClearPrior();
    }

    /// <summary>A rejection after acceptance that a response made, which removing that response undoes.</summary>
    internal bool RestoresPriorOutcome => RejectedAfterAcceptance && PriorOutcome is not null;

    internal void SetOutcome(NibrsSubmissionOutcome outcome, NibrsOutcomeSource source, Guid? responseId, bool rejectedAfterAcceptance, DateTime nowUtc)
    {
        if (rejectedAfterAcceptance && !RejectedAfterAcceptance)
        {
            PriorOutcome = Outcome;
            PriorOutcomeSource = OutcomeSource;
            PriorOutcomeResponseId = OutcomeResponseId;
            PriorOutcomeAtUtc = OutcomeAtUtc;
        }
        Outcome = outcome;
        OutcomeSource = source;
        OutcomeResponseId = responseId;
        OutcomeAtUtc = nowUtc;
        RejectedAfterAcceptance = rejectedAfterAcceptance;
    }

    internal void ResetOutcome()
    {
        Outcome = NibrsSubmissionOutcome.Pending;
        OutcomeSource = null;
        OutcomeResponseId = null;
        OutcomeAtUtc = null;
        RejectedAfterAcceptance = false;
        ClearPrior();
    }

    /// <summary>The acceptance a rejection replaced came from a response now removed: the rejection stands alone.</summary>
    internal void DropPriorOutcome()
    {
        RejectedAfterAcceptance = false;
        ClearPrior();
    }

    internal void RestorePriorOutcome()
    {
        Outcome = PriorOutcome!.Value;
        OutcomeSource = PriorOutcomeSource;
        OutcomeResponseId = PriorOutcomeResponseId;
        OutcomeAtUtc = PriorOutcomeAtUtc;
        RejectedAfterAcceptance = false;
        ClearPrior();
    }

    private void ClearPrior()
    {
        PriorOutcome = null;
        PriorOutcomeSource = null;
        PriorOutcomeResponseId = null;
        PriorOutcomeAtUtc = null;
    }

    internal bool MarkReportStateUpdated(DateTime nowUtc)
    {
        if (Outcome is NibrsSubmissionOutcome.None or NibrsSubmissionOutcome.Pending or NibrsSubmissionOutcome.Withdrawn)
            throw new DomainException("nibrs.submission.no-outcome", "This report has no outcome to record on its state yet.");
        if (ReportStateUpdatedAtUtc is not null)
            return false;
        ReportStateUpdatedAtUtc = nowUtc;
        return true;
    }
}

/// <summary>What the preparation knows of one report it considered (roadmap 1.15, D3 to D5, D10), for <see cref="NibrsSubmission.AddItem"/>.</summary>
public sealed record NibrsSubmissionEntry
{
    public required NibrsSubmissionAction Action { get; init; }

    /// <summary>The record the report is built from; null for the zero report.</summary>
    public NibrsReportSourceKind? SourceKind { get; init; }
    public Guid? SourceId { get; init; }
    public long? SourceRecordNumber { get; init; }

    /// <summary>The report as written, for a first report and a replacement (may be null for a held one that was never built).</summary>
    public INibrsReport? Report { get; init; }

    /// <summary>The keys the state accepted, which a replacement's or a delete's D names (D4).</summary>
    public NibrsReportKeys? DeleteKeys { get; init; }

    public IReadOnlyList<NibrsContributingRecord> ContributingRecords { get; init; } = [];

    /// <summary>Why it is held; none when it is written.</summary>
    public IReadOnlyList<string> HoldReasons { get; init; } = [];

    /// <summary>The check's or the writer's error numbers that held it.</summary>
    public IReadOnlyList<string> HeldRules { get; init; } = [];

    public int? FirstLine { get; init; }
    public int? LastLine { get; init; }
    public int? DeleteLine { get; init; }
}

/// <summary>A file as written or received: its name, its bytes and its line count.</summary>
public sealed record NibrsSubmissionFileContent(string FileName, byte[] Content, int LineCount)
{
    public const int FileNameMaxLength = 200;
}

/// <summary>
/// A submission's file, stored exactly as it was written and never changed (D24): a download returns these bytes. Not an
/// aggregate, so the jurisdiction and agency query filters are added by hand.
/// </summary>
public sealed class NibrsSubmissionStoredFile : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid SubmissionId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public byte[] Content { get; private set; } = [];
    public string Sha256 { get; private set; } = string.Empty;
    public int Length { get; private set; }
    public int LineCount { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private NibrsSubmissionStoredFile() { } // EF Core materialization

    internal NibrsSubmissionStoredFile(NibrsSubmission submission, NibrsSubmissionFileContent file, DateTime nowUtc)
    {
        var name = CheckedName(file.FileName);
        if (file.Content is not { Length: > 0 })
            throw new ArgumentException("A submission's file is not empty.", nameof(file));
        if (file.LineCount < 1)
            throw new ArgumentException("A submission's file holds at least one line.", nameof(file));
        Id = Guid.NewGuid();
        JurisdictionId = submission.JurisdictionId;
        AgencyId = submission.AgencyId;
        SubmissionId = submission.Id;
        FileName = name;
        Content = file.Content.ToArray();
        Sha256 = NibrsSubmission.HashOf(Content);
        Length = Content.Length;
        LineCount = file.LineCount;
        CreatedAtUtc = nowUtc;
    }

    /// <summary>
    /// A plain file name: no folder, quote or control character (a download names it in its header), at most
    /// <see cref="NibrsSubmissionFileContent.FileNameMaxLength"/> characters.
    /// </summary>
    internal static string CheckedName(string? fileName)
    {
        var name = fileName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > NibrsSubmissionFileContent.FileNameMaxLength
            || name.IndexOfAny(['/', '\\', '"']) >= 0 || name.Any(char.IsControl) || name is "." or "..")
        {
            throw new DomainException("nibrs.submission.file-name",
                $"A file name is up to {NibrsSubmissionFileContent.FileNameMaxLength} characters, with no folder, quote or control character.");
        }
        return name;
    }
}

/// <summary>
/// A response file the state returned for a submission (D13, D24), kept as received with what its reader made of it. Removed
/// (never deleted) when it was loaded against the wrong expectation. Not an aggregate, so the jurisdiction and agency query
/// filters are added by hand.
/// </summary>
public sealed class NibrsSubmissionResponse : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid SubmissionId { get; private set; }

    /// <summary>Its place among the submission's responses loaded and not removed, 1 first: they are removed latest first.</summary>
    public int Sequence { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public byte[] Content { get; private set; } = [];
    public string Sha256 { get; private set; } = string.Empty;
    public int Length { get; private set; }
    public int LineCount { get; private set; }
    public NibrsSubmissionResponseKind Kind { get; private set; }

    /// <summary>The EDS ending record (ORI 999999999) was in it: the state reported nothing beyond its lines.</summary>
    public bool HasEndingRecord { get; private set; }
    public int MatchedCount { get; private set; }
    public int UnmatchedCount { get; private set; }
    public DateTime LoadedAtUtc { get; private set; }
    public Guid LoadedByUserId { get; private set; }
    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }

    private NibrsSubmissionResponse() { } // EF Core materialization

    internal NibrsSubmissionResponse(
        NibrsSubmission submission, int sequence, NibrsSubmissionFileContent file, NibrsSubmissionResponseKind kind, bool hasEndingRecord,
        int matched, int unmatched, Guid userId, DateTime nowUtc)
    {
        var name = NibrsSubmissionStoredFile.CheckedName(file.FileName);
        if (file.Content is not { Length: > 0 })
            throw new DomainException("nibrs.submission.response-empty", "The response file is empty.");
        if (hasEndingRecord && kind != NibrsSubmissionResponseKind.ErrorDataSet)
            throw new ArgumentException("Only an Error Data Set has an ending record.", nameof(hasEndingRecord));
        Id = Guid.NewGuid();
        JurisdictionId = submission.JurisdictionId;
        AgencyId = submission.AgencyId;
        SubmissionId = submission.Id;
        Sequence = sequence;
        FileName = name;
        Content = file.Content.ToArray();
        Sha256 = NibrsSubmission.HashOf(Content);
        Length = Content.Length;
        LineCount = Math.Max(0, file.LineCount);
        Kind = kind;
        HasEndingRecord = hasEndingRecord;
        MatchedCount = matched;
        UnmatchedCount = unmatched;
        LoadedAtUtc = nowUtc;
        LoadedByUserId = userId;
    }

    internal void MarkRemoved(Guid userId, DateTime nowUtc)
    {
        RemovedAtUtc = nowUtc;
        RemovedByUserId = userId;
    }
}

/// <summary>
/// One error or warning line the state returned (D13), or an error number the clerk recorded by hand: the item it was
/// matched to (none when it matched nothing), the response it came from (none when recorded by hand), and what it says. The
/// value in error is shown only to a reader who may open the record. Not an aggregate, so the jurisdiction and agency query
/// filters are added by hand.
/// </summary>
public sealed class NibrsSubmissionResult : IMultiTenant, IAgencyOwned
{
    public const int NumberMaxLength = 10;
    public const int SegmentLevelMaxLength = 2;
    public const int DataElementMaxLength = 5;
    public const int ValueMaxLength = 12;
    public const int MessageMaxLength = 200;
    public const int ReturnedNumberMaxLength = 12;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid SubmissionId { get; private set; }
    public Guid? ResponseId { get; private set; }
    public Guid? ItemId { get; private set; }
    public NibrsSubmissionResultKind Kind { get; private set; }

    /// <summary>The error number, or a warning's violation number.</summary>
    public string Number { get; private set; } = string.Empty;
    public string? SegmentLevel { get; private set; }
    public string? DataElement { get; private set; }
    public string? ValueInError { get; private set; }

    /// <summary>The state's message, as returned (free text the state wrote).</summary>
    public string? Message { get; private set; }

    /// <summary>The Submission Record Number the line names: a physical line of the submission's file.</summary>
    public int? SubmissionRecordNumber { get; private set; }

    /// <summary>The incident or transaction number as returned.</summary>
    public string? ReturnedNumber { get; private set; }

    /// <summary>The line of the response file it was read from.</summary>
    public int? ResponseLine { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private NibrsSubmissionResult() { } // EF Core materialization

    /// <summary>A line of <paramref name="response"/> (or, with none, an error the clerk recorded), matched to <paramref name="item"/> if any.</summary>
    public static NibrsSubmissionResult Returned(
        NibrsSubmission submission, NibrsSubmissionResponse? response, NibrsSubmissionItem? item, NibrsSubmissionResultKind kind,
        string number, string? segmentLevel, string? dataElement, string? valueInError, string? message,
        int? submissionRecordNumber, string? returnedNumber, int? responseLine, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(submission);
        if (response is not null && response.SubmissionId != submission.Id)
            throw new ArgumentException("The response belongs to another submission.", nameof(response));
        if (item is not null && item.SubmissionId != submission.Id)
            throw new ArgumentException("The item belongs to another submission.", nameof(item));
        if (response?.RemovedAtUtc is not null)
            throw new DomainException("nibrs.submission.response-removed", "This response is removed.");
        if (string.IsNullOrWhiteSpace(number))
            throw new ArgumentException("A result carries its error or violation number.", nameof(number));
        return new NibrsSubmissionResult
        {
            Id = Guid.NewGuid(),
            JurisdictionId = submission.JurisdictionId,
            AgencyId = submission.AgencyId,
            SubmissionId = submission.Id,
            ResponseId = response?.Id,
            ItemId = item?.Id,
            Kind = kind,
            Number = Cut(number, NumberMaxLength)!,
            SegmentLevel = Cut(segmentLevel, SegmentLevelMaxLength),
            DataElement = Cut(dataElement, DataElementMaxLength),
            ValueInError = Cut(valueInError, ValueMaxLength),
            Message = Cut(message, MessageMaxLength),
            SubmissionRecordNumber = submissionRecordNumber,
            ReturnedNumber = Cut(returnedNumber, ReturnedNumberMaxLength),
            ResponseLine = responseLine,
            CreatedAtUtc = nowUtc,
        };
    }

    private static string? Cut(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}

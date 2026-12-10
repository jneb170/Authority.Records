using System.Globalization;
using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// Loads a response file the state returned for a sent or closed submission (roadmap 1.15, "Responses"; D13 to D15), the
/// clerk's upload, kept as received (D24) with a result line for each of its records:
/// <list type="number">
/// <item><b>Read</b> by <see cref="NibrsResponseReader"/>: the FBI's Error Data Set or Warning Data Set by its longest line; a
/// file in neither is kept as <see cref="NibrsSubmissionResponseKind.Other"/>, matches nothing, and the clerk records outcomes by
/// hand.</item>
/// <item><b>Checked to be this submission's</b>: every record's year and month are the submission file's header month and year
/// (D2) and its ORI the submission's (<see cref="NibrsResponseLayouts.EndingRecordOri"/> on the ending record); every record
/// number that is given names a line of this submission's file carrying the very incident or transaction number the record
/// names. Otherwise the whole file is refused (<c>nibrs.submission.response-mismatch</c>) and nothing is recorded: a line
/// matched to the wrong report would record an outcome, an acceptance or a deletion, the state never made. A response that
/// passes the same checks against another sent or closed submission of the same month, a withdrawn one included (the state may have
/// received it after all; a correction run whose reports sit at the same lines; an EDS holding only its ending record fits
/// any), could be either's: it is refused
/// (<c>nibrs.submission.response-ambiguous</c>) unless the clerk confirms it answers this one
/// (<paramref name="ThisSubmissionConfirmed"/>), since accepting the rest against the wrong one would record acceptances the
/// state never made.</item>
/// <item><b>Matched</b> (<see cref="NibrsResponseMatching"/>): by its record number when given; when the FBI left it blank (a
/// missing segment), by the incident or transaction number among this submission's written items, when exactly one carries it.
/// Any other line is kept and listed unmatched.</item>
/// <item><b>Outcomes from errors</b> (an EDS): an item with an error is rejected, an accepted one included (D15: the report
/// state stays accepted). A replacement's halves are judged by line: an error on its report and none on its D records the
/// state's deletion; an error on its D and none on the report records that the state holds what was sent (D14); errors on both
/// leave the report state as it is; an error with no record number on a replacement leaves it pending for the clerk's outcome,
/// since it cannot say which half failed, and so does any error on a replacement when the same file holds an error naming
/// neither a line nor a report. A warning (a WDS) only marks its item; the clerk's
/// <see cref="AcceptRemainingNibrsItemsCommand"/> then accepts it with warnings.</item>
/// </list>
/// A file already loaded against any of the agency's submissions (its SHA-256, a removed one aside) is refused
/// (<c>nibrs.submission.response-loaded</c>). <c>nibrs.submit</c>, agency-wide only. The file's text is never logged: the
/// request prints neither its name nor its content.
/// </summary>
/// <param name="FileName">The file's name, as uploaded: no folder, quote or control character, up to 200 characters.</param>
/// <param name="Content">The file, up to <see cref="LoadNibrsSubmissionResponseValidator.MaxBytes"/>.</param>
/// <param name="ReceivedOn">The date the state answered, the agency's, not after today nor before the file was sent; today if not given.</param>
/// <param name="ThisSubmissionConfirmed">The clerk confirms the response answers this submission, when it would fit another of the same month too.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record LoadNibrsSubmissionResponseCommand(
    Guid SubmissionId, string FileName, byte[] Content, DateOnly? ReceivedOn = null, bool ThisSubmissionConfirmed = false)
    : IRequest<NibrsSubmissionResponseLoadedDto>, IRateLimitedCommand
{
    /// <summary>Never prints the file or its name: a log line that quotes the request quotes this.</summary>
    public override string ToString() =>
        $"{nameof(LoadNibrsSubmissionResponseCommand)} {{ SubmissionId = {SubmissionId}, Length = {Content?.Length ?? 0} }}";
}

/// <summary>
/// Removes a response loaded against the wrong expectation (roadmap 1.15, "Responses"), latest first, while none of its
/// outcomes has reached a report state (<see cref="NibrsSubmission.RemoveResponse"/>): the outcomes it set go back to pending, an
/// acceptance its rejection replaced (D15) comes back, and its result lines go with it. A Warning Data Set sets no outcome, but
/// its warnings make an acceptance one with warnings: once such an acceptance has reached its report state, the warnings stay
/// (<c>nibrs.submission.response-reached-reports</c>). Nor is a response removed once a report it would put back to pending has
/// been carried by another submission since (a correction run): the report would then wait at the state twice (D16), and the
/// rest accepted on this one could record its older copy (<c>nibrs.submission.response-superseded</c>). The response itself
/// is kept, marked removed, and can be loaded again.
/// <c>nibrs.submit</c>, agency-wide only.
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record RemoveNibrsSubmissionResponseCommand(Guid SubmissionId, Guid ResponseId) : IRequest;

/// <summary>
/// Accepts every written item still pending with no error, in one action, once the state's Error Data Set with its ending
/// record is loaded (roadmap 1.15, "Responses" 5): accepted, or accepted with warnings when a warning names it. For the Texas
/// format the clerk also confirms that DPS reported nothing else (<paramref name="StateReportedNothingElse"/>), since DPS's
/// T- errors do not fit the EDS's three-character error number. Each acceptance is recorded on the report state (D14): a first
/// report or replacement as the file held it, then the record's current report applied; a delete as deleted; a zero report on
/// its item. The acceptances are the ending record's response's, so it can no longer be removed. A replacement left pending
/// for the clerk (an error with no record number) is not accepted, nor an item carrying the number of an error matched to no
/// item (more than one carries it); an error naming neither a line nor a report refuses the whole action
/// (<c>nibrs.submission.unmatched-errors</c>), since it may be about any of them. <c>nibrs.submit</c>, agency-wide only.
/// </summary>
/// <param name="AcceptedOn">The date the state accepted them, the agency's, not after today nor before the file was sent; today if not given.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record AcceptRemainingNibrsItemsCommand(Guid SubmissionId, DateOnly? AcceptedOn = null, bool StateReportedNothingElse = false)
    : IRequest<NibrsRemainingAcceptedDto>;

/// <summary>
/// A response file as loaded, exactly as received (D24), audited as an Export naming the submission, the source of every item
/// it matched, or whose number an unmatched line carries, and the arrests and citations behind them, since its lines carry
/// their values in error (D23). A removed response matches nothing any longer, a file in neither of the FBI's formats matched
/// nothing to begin with, and an error naming neither a line nor a report may be about any of them, so each names every
/// written item's, as the submission's file does. Refused when it would name more
/// records than one audit row holds (<c>AuditBehavior.MaxSubjects</c>). <c>nibrs.submit</c>,
/// agency-wide only.
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Export, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record GetNibrsSubmissionResponseQuery(Guid SubmissionId, Guid ResponseId) : IRequest<NibrsSubmissionResponseFileDto>;

/// <summary>What loading a response did.</summary>
/// <param name="WhyOther">Why the file is in neither of the FBI's formats, when it is not (it is kept and matches nothing).</param>
/// <param name="MatchedCount">Records matched to an item of this submission.</param>
/// <param name="UnmatchedCount">Records matched to none, every one listed in <paramref name="Unmatched"/> up to <see cref="LoadNibrsSubmissionResponseHandler.MaxUnmatchedListed"/>.</param>
/// <param name="RejectedCount">Items it rejected that were pending.</param>
/// <param name="RejectedAfterAcceptanceCount">Items it rejected that the state had accepted (D15).</param>
/// <param name="WarnedCount">Items a warning names.</param>
/// <param name="LeftForClerkCount">Replacements with an error that names no line: pending, for the clerk's outcome.</param>
/// <param name="DeletionsRecorded">Rejected replacements whose D the state carried out: recorded deleted.</param>
/// <param name="ReplacementsRecorded">Rejected replacements whose report the state holds: recorded as sent (D14).</param>
/// <param name="EndingRecordLoaded">An Error Data Set with its ending record is loaded, so the rest can be accepted.</param>
public sealed record NibrsSubmissionResponseLoadedDto(
    Guid SubmissionId,
    Guid ResponseId,
    int Sequence,
    NibrsSubmissionResponseKind Kind,
    string? WhyOther,
    bool HasEndingRecord,
    int LineCount,
    int MatchedCount,
    int UnmatchedCount,
    int RejectedCount,
    int RejectedAfterAcceptanceCount,
    int WarnedCount,
    int LeftForClerkCount,
    int DeletionsRecorded,
    int ReplacementsRecorded,
    IReadOnlyList<NibrsUnmatchedResultDto> Unmatched,
    NibrsSubmissionStatus SubmissionStatus,
    bool EndingRecordLoaded);

/// <summary>A record of the response that matched no item of this submission, as the state wrote it (the clerk uploaded it).</summary>
public sealed record NibrsUnmatchedResultDto(
    int ResponseLine,
    NibrsSubmissionResultKind Kind,
    string Number,
    string? SegmentLevel,
    string? DataElement,
    string? ReturnedNumber,
    int? SubmissionRecordNumber,
    string? ValueInError,
    string? Message);

/// <summary>What accepting the rest did.</summary>
/// <param name="LeftPendingCount">Written items still pending: a replacement left for the clerk, or an item with an error not yet decided.</param>
public sealed record NibrsRemainingAcceptedDto(
    Guid SubmissionId,
    int AcceptedCount,
    int AcceptedWithWarningsCount,
    int LeftPendingCount,
    NibrsSubmissionStatus SubmissionStatus);

/// <summary>A response file as stored.</summary>
public sealed record NibrsSubmissionResponseFileDto(
    Guid SubmissionId,
    Guid ResponseId,
    string FileName,
    [property: AuditRedact(AuditMask.Omit)] byte[] Content,
    string Sha256,
    NibrsSubmissionResponseKind Kind,
    int LineCount,
    bool Removed) : IAuditSubjects
{
    /// <summary>The records its lines are about; never serialized (not public).</summary>
    internal IReadOnlyList<AuditSubject> DrawnFrom { get; init; } = [];

    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.NibrsSubmission, SubmissionId), .. DrawnFrom];
}

public sealed class LoadNibrsSubmissionResponseValidator : AbstractValidator<LoadNibrsSubmissionResponseCommand>
{
    /// <summary>The largest response file loaded: 20 MB of text ("Responses").</summary>
    public const int MaxBytes = 20 * 1024 * 1024;

    public LoadNibrsSubmissionResponseValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.FileName).NotEmpty().WithMessage("Name the response file.")
            .MaximumLength(NibrsSubmissionFileContent.FileNameMaxLength)
            .WithMessage($"A file name is up to {NibrsSubmissionFileContent.FileNameMaxLength} characters.");
        RuleFor(x => x.Content)
            .Must(c => c is { Length: > 0 }).WithMessage("The response file is empty.")
            .Must(c => c is null || c.Length <= MaxBytes).WithMessage($"A response file is at most {MaxBytes / (1024 * 1024)} MB.");
        RuleFor(x => x.ReceivedOn)
            .Must(on => on is not { } date || date <= DateOnly.FromDateTime(clock.Now))
            .WithMessage("The date the state answered can't be after today.");
    }
}

public sealed class RemoveNibrsSubmissionResponseValidator : AbstractValidator<RemoveNibrsSubmissionResponseCommand>
{
    public RemoveNibrsSubmissionResponseValidator()
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.ResponseId).NotEmpty();
    }
}

public sealed class AcceptRemainingNibrsItemsValidator : AbstractValidator<AcceptRemainingNibrsItemsCommand>
{
    public AcceptRemainingNibrsItemsValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.AcceptedOn)
            .Must(on => on is not { } date || date <= DateOnly.FromDateTime(clock.Now))
            .WithMessage("The date the state accepted them can't be after today.");
    }
}

public sealed class GetNibrsSubmissionResponseValidator : AbstractValidator<GetNibrsSubmissionResponseQuery>
{
    public GetNibrsSubmissionResponseValidator()
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.ResponseId).NotEmpty();
    }
}

public sealed class LoadNibrsSubmissionResponseHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<LoadNibrsSubmissionResponseCommand, NibrsSubmissionResponseLoadedDto>
{
    /// <summary>The most unmatched lines the answer lists; the count says how many there are.</summary>
    public const int MaxUnmatchedListed = 100;

    public async Task<NibrsSubmissionResponseLoadedDto> Handle(LoadNibrsSubmissionResponseCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        NibrsSubmissionResponseSupport.EnsureAnswerable(submission);
        var settings = await AgencyNibrsSettings.GetAsync(db, submission.AgencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = settings.Today(now);
        var receivedOn = NibrsSubmissionSendingSupport.AnsweredOn(submission, request.ReceivedOn, today);
        var userId = modification.UserId;

        // The same file twice, against this submission or another of the agency's, would repeat or misplace its outcomes.
        var sha = Convert.ToHexString(SHA256.HashData(request.Content));
        var loaded = await db.NibrsSubmissionResponses.AsNoTracking()
            .Where(r => r.JurisdictionId == submission.JurisdictionId && r.AgencyId == submission.AgencyId && r.Sha256 == sha && r.RemovedAtUtc == null)
            .Join(db.NibrsSubmissions.AsNoTracking(), r => r.SubmissionId, s => s.Id, (r, s) => new { s.ReportingYear, s.ReportingMonth, s.Sequence })
            .FirstOrDefaultAsync(cancellationToken);
        if (loaded is not null)
        {
            throw new DomainException("nibrs.submission.response-loaded", string.Create(CultureInfo.InvariantCulture,
                $"This response file is already loaded, against submission {loaded.Sequence} for {loaded.ReportingMonth:00}/{loaded.ReportingYear}."));
        }

        var read = NibrsResponseReader.Read(request.Content);
        IReadOnlyList<NibrsResponseMatch> matches = [];
        if (read.Kind != NibrsSubmissionResponseKind.Other)
        {
            matches = NibrsResponseMatching.CheckAndMatch(submission, await SubmittedLinesAsync(submission, cancellationToken), read);
            if (!request.ThisSubmissionConfirmed)
                await EnsureNotAnotherSubmissionsAsync(submission, read, cancellationToken);
        }
        var matched = matches.Count(m => m.Item is not null);
        var unmatched = matches.Where(m => m.Item is null).ToList();

        var response = submission.RecordResponse(
            new NibrsSubmissionFileContent(request.FileName, request.Content, read.LineCount), read.Kind, read.HasEndingRecord, matched,
            unmatched.Count, userId, now);
        db.NibrsSubmissionResponses.Add(response);
        foreach (var match in matches)
        {
            var record = match.Record;
            db.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(
                submission, response, match.Item, record.Kind, record.Number!, record.SegmentLevel, record.DataElement, record.Value,
                record.Message, record.SubmissionRecordNumber, record.IncidentNumber, record.Line, now));
        }

        var counts = new OutcomeCounts();
        var firstRows = new List<Guid>();
        if (read.Kind == NibrsSubmissionResponseKind.ErrorDataSet)
        {
            // An error naming neither a line nor a report may be about either half of any replacement: none is judged by line.
            var unattributed = matches.Any(m => m.Item is null && m.Record.SubmissionRecordNumber is null && m.Record.IncidentNumber is null);
            foreach (var errors in matches.Where(m => m.Item is not null).GroupBy(m => m.Item!.Id))
            {
                var write = await RejectAsync(submission, response, errors.ToList(), unattributed, receivedOn, today, userId, now, counts, cancellationToken);
                if (write.FirstRow)
                    firstRows.Add(errors.Key);
            }
        }
        counts.Warned = read.Kind == NibrsSubmissionResponseKind.WarningDataSet
            ? matches.Where(m => m.Item is not null).Select(m => m.Item!.Id).Distinct().Count()
            : 0;

        await NibrsSubmissionSendingSupport.SaveAsync(db, submission, firstRows, cancellationToken);

        var endingLoaded = read.HasEndingRecord || await NibrsSubmissionResponseSupport.EndingResponseQuery(db, submission).AnyAsync(cancellationToken);
        return new NibrsSubmissionResponseLoadedDto(
            submission.Id, response.Id, response.Sequence, read.Kind, read.WhyOther, read.HasEndingRecord, read.LineCount, matched,
            unmatched.Count, counts.Rejected, counts.RejectedAfterAcceptance, counts.Warned, counts.LeftForClerk, counts.Deletions,
            counts.Replacements,
            unmatched.Take(MaxUnmatchedListed).Select(m => new NibrsUnmatchedResultDto(
                m.Record.Line, m.Record.Kind, m.Record.Number!, m.Record.SegmentLevel, m.Record.DataElement, m.Record.IncidentNumber,
                m.Record.SubmissionRecordNumber, m.Record.Value, m.Record.Message)).ToList(),
            submission.Status, endingLoaded);
    }

    /// <summary>
    /// One item's errors from this response (D13 to D15): rejected, and for a pending replacement whose failed half the lines
    /// tell, that half's counterpart recorded on the report state. Nothing reaches the report state unless this response set the
    /// item's rejection: an item already rejected (by hand or an earlier response) or resolved keeps its state as it is.
    /// </summary>
    private async Task<NibrsReportStateWrite> RejectAsync(
        NibrsSubmission submission, NibrsSubmissionResponse response, IReadOnlyList<NibrsResponseMatch> errors, bool unattributed,
        DateOnly receivedOn, DateOnly today, Guid userId, DateTime now, OutcomeCounts counts, CancellationToken cancellationToken)
    {
        var item = errors[0].Item!;
        var before = item.Outcome;
        var replacementPending = item.Action == NibrsSubmissionAction.Replace && before == NibrsSubmissionOutcome.Pending;
        if (replacementPending && (unattributed || errors.Any(e => e.Half == NibrsLineHalf.Unknown)))
        {
            counts.LeftForClerk++;
            return NibrsReportStateWrite.Unchanged;
        }

        if (!submission.RecordOutcome(item.Id, NibrsSubmissionOutcome.Rejected, response, now))
            return NibrsReportStateWrite.Unchanged;
        if (before is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings)
        {
            counts.RejectedAfterAcceptance++;
            return NibrsReportStateWrite.Unchanged;
        }

        counts.Rejected++;
        if (!replacementPending)
            return NibrsReportStateWrite.Unchanged;
        var onDelete = errors.Any(e => e.Half == NibrsLineHalf.Delete);
        var onReport = errors.Any(e => e.Half == NibrsLineHalf.Report);
        if (onReport && !onDelete)
        {
            // The D went through and the new report was refused: the state holds no copy now (sent next time with no D).
            counts.Deletions++;
            return await NibrsSubmissionOutcomes.RecordDeletionAsync(db, submission, item.Id, receivedOn, today, userId, now, cancellationToken);
        }
        if (onDelete && !onReport)
        {
            // The D was refused ("not on file") and the report taken: the state holds what was sent.
            counts.Replacements++;
            return await NibrsSubmissionOutcomes.RecordReplacementReportAcceptedAsync(db, submission, item.Id, receivedOn, today, userId, now, cancellationToken);
        }
        return NibrsReportStateWrite.Unchanged;
    }

    /// <summary>
    /// Refuses a response that fits another sent, closed or withdrawn submission as well as this one: its month, ORI and every
    /// record number line up with both files, so nothing in it says which it answers. A withdrawn one counts: the state may have
    /// received it after all (as <see cref="NibrsSubmissionFacts.CargoTheftLockedAsync"/> also holds). An unsent one has no
    /// response. Only the same reporting month can share a header month while the header carries the reporting month (D2,
    /// <see cref="NibrsFileReadings.SubmissionMonthIsReportingMonth"/>); were it the month written, every sent file is checked.
    /// </summary>
    private async Task EnsureNotAnotherSubmissionsAsync(NibrsSubmission submission, NibrsResponseFile read, CancellationToken cancellationToken)
    {
        var sameMonthOnly = NibrsFileReadings.SubmissionMonthIsReportingMonth;
        var siblings = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.JurisdictionId == submission.JurisdictionId && s.AgencyId == submission.AgencyId && s.Id != submission.Id
                        && (!sameMonthOnly || (s.ReportingYear == submission.ReportingYear && s.ReportingMonth == submission.ReportingMonth))
                        && (s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed || s.Status == NibrsSubmissionStatus.Withdrawn))
            .OrderBy(s => s.Sequence)
            .ToListAsync(cancellationToken);
        foreach (var sibling in siblings)
        {
            try
            {
                NibrsResponseMatching.CheckAndMatch(sibling, await SubmittedLinesAsync(sibling, cancellationToken), read);
            }
            catch (Exception ex) when (ex is DomainException or InvalidDataException
                                           || ex.Message == NibrsSubmissionCommandSupport.NotFound)
            {
                // Not the sibling's, or a sibling whose file can't be read back: nothing it holds fits the response.
                continue;
            }
            throw new DomainException("nibrs.submission.response-ambiguous", string.Create(CultureInfo.InvariantCulture,
                $"This response fits submission {sibling.Sequence}{(sibling.Status == NibrsSubmissionStatus.Withdrawn ? " (withdrawn)" : "")}, sent on {sibling.SentOn:yyyy-MM-dd}, as well as this one, sent on {submission.SentOn:yyyy-MM-dd}: nothing in it says which it answers. Confirm it answers this submission to load it."));
        }
    }

    private async Task<IReadOnlyList<NibrsSubmittedLine>> SubmittedLinesAsync(NibrsSubmission submission, CancellationToken cancellationToken)
    {
        var file = await db.NibrsSubmissionFiles.AsNoTracking()
                       .SingleOrDefaultAsync(f => f.SubmissionId == submission.Id && f.AgencyId == submission.AgencyId, cancellationToken)
                   ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);
        if (!string.Equals(file.Sha256, submission.FileSha256, StringComparison.Ordinal))
            throw new InvalidDataException("The stored file is not the one this submission wrote.");
        return NibrsSubmittedLine.ReadFile(file.Content);
    }

    private sealed class OutcomeCounts
    {
        public int Rejected { get; set; }
        public int RejectedAfterAcceptance { get; set; }
        public int Warned { get; set; }
        public int LeftForClerk { get; set; }
        public int Deletions { get; set; }
        public int Replacements { get; set; }
    }
}

public sealed class RemoveNibrsSubmissionResponseHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<RemoveNibrsSubmissionResponseCommand>
{
    public async Task Handle(RemoveNibrsSubmissionResponseCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        var response = await db.NibrsSubmissionResponses
                           .SingleOrDefaultAsync(r => r.Id == request.ResponseId && r.SubmissionId == submission.Id && r.AgencyId == submission.AgencyId, cancellationToken)
                       ?? throw new InvalidOperationException(NibrsSubmissionResponseSupport.ResponseNotFound);
        var results = await db.NibrsSubmissionResults.Where(r => r.SubmissionId == submission.Id && r.ResponseId == response.Id).ToListAsync(cancellationToken);
        if (response.Kind == NibrsSubmissionResponseKind.WarningDataSet && response.RemovedAtUtc is null)
        {
            var warned = results.Where(r => r.ItemId != null).Select(r => r.ItemId!.Value).ToHashSet();
            if (submission.Items.Any(i => warned.Contains(i.Id) && i.Outcome == NibrsSubmissionOutcome.AcceptedWithWarnings && i.ReportStateUpdatedAtUtc is not null))
            {
                throw new DomainException("nibrs.submission.response-reached-reports",
                    "Its warnings went into acceptances already recorded on the reports, so it can't be removed.");
            }
        }
        await EnsureNotCarriedSinceAsync(submission, response, cancellationToken);
        submission.RemoveResponse(response, modification.UserId, DateTime.UtcNow);

        // Its result lines go with it (the domain's note): the outcomes they set are undone above.
        db.NibrsSubmissionResults.RemoveRange(results);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The reports this response's removal would put back to pending (an outcome it set that restores no acceptance) must not be
    /// in another submission that is prepared, sent or closed: D16 keeps a report in one submission awaiting its outcome.
    /// </summary>
    private async Task EnsureNotCarriedSinceAsync(NibrsSubmission submission, NibrsSubmissionResponse response, CancellationToken cancellationToken)
    {
        var reopened = submission.Items
            .Where(i => i.OutcomeResponseId == response.Id && !(i.RejectedAfterAcceptance && i.PriorOutcome is not null) && i.SourceId is not null)
            .Select(i => i.SourceId!.Value)
            .ToList();
        if (reopened.Count == 0)
            return;
        var carried = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.JurisdictionId == submission.JurisdictionId && s.AgencyId == submission.AgencyId && s.Id != submission.Id
                        && (s.Status == NibrsSubmissionStatus.Prepared || s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed))
            .SelectMany(s => s.Items)
            .AnyAsync(i => !i.Held && i.SourceId != null && reopened.Contains(i.SourceId.Value), cancellationToken);
        if (carried)
        {
            throw new DomainException("nibrs.submission.response-superseded",
                "A report this response decided has been sent again in another submission since, so removing it would leave that report waiting at the state twice.");
        }
    }
}

public sealed class AcceptRemainingNibrsItemsHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<AcceptRemainingNibrsItemsCommand, NibrsRemainingAcceptedDto>
{
    public async Task<NibrsRemainingAcceptedDto> Handle(AcceptRemainingNibrsItemsCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        NibrsSubmissionResponseSupport.EnsureAnswerable(submission);
        var ending = await NibrsSubmissionResponseSupport.EndingResponseQuery(db, submission).OrderByDescending(r => r.Sequence).FirstOrDefaultAsync(cancellationToken)
                     ?? throw new DomainException("nibrs.submission.no-ending-record",
                         "Load the state's Error Data Set with its ending record first: until then the state may still report errors.");
        if (submission.Format == NibrsSubmissionFormat.TexasDpsFlatFile && !request.StateReportedNothingElse)
        {
            throw new DomainException("nibrs.submission.confirm-nothing-else",
                "Confirm that DPS reported nothing else for this submission: its own errors (T- numbers) are not in the Error Data Set.");
        }

        var settings = await AgencyNibrsSettings.GetAsync(db, submission.AgencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = settings.Today(now);
        var acceptedOn = NibrsSubmissionSendingSupport.AnsweredOn(submission, request.AcceptedOn, today);
        var userId = modification.UserId;

        // Any error on an item, from a response or recorded by hand, keeps it out: the clerk decides it.
        var named = await db.NibrsSubmissionResults.AsNoTracking()
            .Where(r => r.SubmissionId == submission.Id && r.ItemId != null)
            .Select(r => new { ItemId = r.ItemId!.Value, r.Kind })
            .Distinct()
            .ToListAsync(cancellationToken);
        var withErrors = named.Where(n => n.Kind == NibrsSubmissionResultKind.Error).Select(n => n.ItemId).ToHashSet();
        var withWarnings = named.Where(n => n.Kind == NibrsSubmissionResultKind.Warning).Select(n => n.ItemId).ToHashSet();
        // An error naming neither a line nor a report may be about any report still pending: none is accepted until the
        // clerk decides them by hand (or removes the response, if it is not this submission's).
        var unmatchedErrors = await db.NibrsSubmissionResults.AsNoTracking()
            .Where(r => r.SubmissionId == submission.Id && r.ItemId == null && r.Kind == NibrsSubmissionResultKind.Error)
            .Select(r => new { r.ReturnedNumber, r.SubmissionRecordNumber, r.ResponseLine })
            .ToListAsync(cancellationToken);
        if (unmatchedErrors.FirstOrDefault(e => e.ReturnedNumber is null && e.SubmissionRecordNumber is null) is { } unattributed)
        {
            throw new DomainException("nibrs.submission.unmatched-errors", string.Create(CultureInfo.InvariantCulture,
                $"An error the state returned (response line {unattributed.ResponseLine}) names no line and no report, so it may be about any report still pending: record their outcomes by hand, or remove that response if it is not this submission's."));
        }
        // An error matched to no item because more than one carries its number is still about one of them: neither is
        // accepted, the clerk decides. One whose number no item carries is about another submission's report.
        var unmatchedErrorNumbers = unmatchedErrors.Where(e => e.ReturnedNumber is not null).Select(e => e.ReturnedNumber!).ToHashSet(StringComparer.Ordinal);

        var accepted = 0;
        var acceptedWithWarnings = 0;
        var firstRows = new List<Guid>();
        var pending = submission.Items
            .Where(i => !i.Held && i.Outcome == NibrsSubmissionOutcome.Pending && !withErrors.Contains(i.Id)
                        && !NibrsResponseMatching.CarriesAny(i, unmatchedErrorNumbers))
            .OrderBy(i => i.DeleteLine ?? i.FirstLine)
            .Select(i => i.Id)
            .ToList();
        foreach (var itemId in pending)
        {
            var warned = withWarnings.Contains(itemId);
            submission.RecordOutcome(itemId, warned ? NibrsSubmissionOutcome.AcceptedWithWarnings : NibrsSubmissionOutcome.Accepted, ending, now);
            var write = await NibrsSubmissionOutcomes.RecordAcceptanceAsync(db, submission, itemId, acceptedOn, today, userId, now, cancellationToken);
            if (write.FirstRow)
                firstRows.Add(itemId);
            if (warned)
                acceptedWithWarnings++;
            else
                accepted++;
        }

        await NibrsSubmissionSendingSupport.SaveAsync(db, submission, firstRows, cancellationToken);
        return new NibrsRemainingAcceptedDto(submission.Id, accepted, acceptedWithWarnings, submission.PendingCount, submission.Status);
    }
}

public sealed class GetNibrsSubmissionResponseHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsSubmissionResponseQuery, NibrsSubmissionResponseFileDto>
{
    public async Task<NibrsSubmissionResponseFileDto> Handle(GetNibrsSubmissionResponseQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = db.Access.AgencyId;
        var submission = await db.NibrsSubmissions.AsNoTracking()
                             .SingleOrDefaultAsync(s => s.Id == request.SubmissionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken)
                         ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);
        var response = await db.NibrsSubmissionResponses.AsNoTracking()
                           .SingleOrDefaultAsync(r => r.Id == request.ResponseId && r.SubmissionId == submission.Id && r.AgencyId == submission.AgencyId, cancellationToken)
                       ?? throw new InvalidOperationException(NibrsSubmissionResponseSupport.ResponseNotFound);

        IReadOnlyList<AuditSubject> drawnFrom;
        if (response.RemovedAtUtc is null && response.Kind != NibrsSubmissionResponseKind.Other)
        {
            var lines = await db.NibrsSubmissionResults.AsNoTracking()
                .Where(r => r.SubmissionId == submission.Id && r.ResponseId == response.Id)
                .Select(r => new { r.ItemId, r.ReturnedNumber, r.SubmissionRecordNumber })
                .ToListAsync(cancellationToken);
            var itemIds = lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).ToHashSet();
            // A line matched to no item still carries the values of every report holding its number (more than one), and one
            // naming neither a line nor a report may be about any of them.
            var unmatchedNumbers = lines.Where(l => l.ItemId == null && l.ReturnedNumber != null).Select(l => l.ReturnedNumber!)
                .ToHashSet(StringComparer.Ordinal);
            var unattributed = lines.Any(l => l.ItemId == null && l.ReturnedNumber == null && l.SubmissionRecordNumber == null);
            drawnFrom = NibrsSubmissionSendingSupport.DrawnFrom(
                submission, i => unattributed || itemIds.Contains(i.Id) || NibrsResponseMatching.CarriesAny(i, unmatchedNumbers));
        }
        else
        {
            drawnFrom = NibrsSubmissionSendingSupport.DrawnFrom(submission);
        }
        NibrsSubmissionSendingSupport.EnsureExportNamesFit(drawnFrom.Count);

        return new NibrsSubmissionResponseFileDto(
            submission.Id, response.Id, response.FileName, response.Content, response.Sha256, response.Kind, response.LineCount,
            response.RemovedAtUtc is not null)
        {
            DrawnFrom = drawnFrom,
        };
    }
}

/// <summary>Which half of a replacement a matched line is on (roadmap 1.15, "Responses" 4).</summary>
public enum NibrsLineHalf
{
    /// <summary>Matched by number with no record number: either half, or the item is not a replacement.</summary>
    Unknown,

    /// <summary>The item's D line.</summary>
    Delete,

    /// <summary>One of the item's report lines.</summary>
    Report,
}

/// <summary>A record of a response and the written item it matched (none when unmatched), with the half of a replacement it is on.</summary>
public sealed record NibrsResponseMatch(NibrsResponseRecord Record, NibrsSubmissionItem? Item, NibrsLineHalf Half);

/// <summary>
/// Checks that a response read in the FBI's layout is this submission's and matches each of its records to a written item
/// (roadmap 1.15, "Responses" 2 and 3). Pure: the submission, its file's lines and the response in; the matches out, or the
/// whole file refused (<c>nibrs.submission.response-mismatch</c>), naming the response's line and never a value from it.
/// <list type="bullet">
/// <item>Every record, the ending record included, carries the file's header month and year (D2), and the submission's ORI
/// (the ending record <see cref="NibrsResponseLayouts.EndingRecordOri"/>).</item>
/// <item>A record number given must name a line of this file that belongs to a written item and carries the incident or
/// transaction number the record names: the line is matched to that item, and to the D or the report of a replacement by
/// which line it is. Otherwise the file is another submission's (a correction run of the same month, say) and is refused
/// whole, rather than matched by number as the specification's "failing that" could be read: a number found among this
/// submission's items would pin another file's error on this one. A record number with a blank incident or transaction
/// number is about that line's report, though nothing confirms it: it is matched to the line's item with the half unknown,
/// so it can reject the item or leave a replacement for the clerk, never record a half on the report state (a line that
/// belongs to no written item refuses the file).</item>
/// <item>With no record number (the FBI leaves it blank for some errors, such as a missing segment), the incident or
/// transaction number among the written items (a report's DE 2 or DE 41, a D's accepted number, the zero report's twelve
/// zeros): matched when exactly one carries it, the half unknown.</item>
/// <item>Anything else, and every line with no number, is unmatched. The ending record is about no report.</item>
/// </list>
/// </summary>
public static class NibrsResponseMatching
{
    public static IReadOnlyList<NibrsResponseMatch> CheckAndMatch(
        NibrsSubmission submission, IReadOnlyList<NibrsSubmittedLine> fileLines, NibrsResponseFile response)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(fileLines);
        ArgumentNullException.ThrowIfNull(response);
        if (fileLines.Count == 0 || fileLines[0].Year is not { } year || fileLines[0].Month is not { } month)
            throw new InvalidDataException("The submission's file has no header month and year.");

        var written = submission.Items.Where(i => !i.Held).ToList();
        var owners = new Dictionary<int, (NibrsSubmissionItem Item, NibrsLineHalf Half)>();
        foreach (var item in written)
        {
            if (item.DeleteLine is { } d)
                owners[d] = (item, NibrsLineHalf.Delete);
            if (item.FirstLine is { } first && item.LastLine is { } last)
            {
                for (var line = first; line <= last; line++)
                    owners[line] = (item, NibrsLineHalf.Report);
            }
        }

        foreach (var record in response.Records)
        {
            if (record.Year != year || record.Month != month)
                throw Mismatch($"Line {record.Line} of the response names another month than this submission's file ({month}/{year}).");
            if (!record.IsEndingRecord && !string.Equals(record.Ori, submission.Ori, StringComparison.Ordinal))
                throw Mismatch($"Line {record.Line} of the response names another ORI than this submission's.");
        }

        var matches = new List<NibrsResponseMatch>();
        foreach (var record in response.Records.Where(r => !r.IsEndingRecord))
        {
            if (record.RecordNumberUnreadable)
                throw Mismatch($"Line {record.Line} of the response has a record number that is not a line number.");
            var number = record.IncidentNumber;
            if (record.SubmissionRecordNumber is { } line)
            {
                if (line > fileLines.Count)
                    throw Mismatch($"Line {record.Line} of the response names line {line} of a file this submission's {fileLines.Count} lines can't hold.");
                if (!owners.TryGetValue(line, out var owner))
                    throw Mismatch($"Line {record.Line} of the response names line {line} of the submission's file, which no report written holds.");
                if (number is null)
                {
                    // About that line's report, unconfirmed: it may reject, never record a half.
                    matches.Add(new NibrsResponseMatch(record, owner.Item, NibrsLineHalf.Unknown));
                    continue;
                }
                if (!string.Equals(fileLines[line - 1].Number, number, StringComparison.Ordinal) || !NumbersOf(owner.Item).Contains(number))
                    throw Mismatch($"Line {record.Line} of the response names line {line} of the submission's file, which holds another report.");
                matches.Add(new NibrsResponseMatch(record, owner.Item, owner.Item.Action == NibrsSubmissionAction.Replace ? owner.Half : NibrsLineHalf.Unknown));
                continue;
            }

            List<NibrsSubmissionItem> carriers = number is null ? [] : written.Where(i => NumbersOf(i).Contains(number)).Take(2).ToList();
            matches.Add(carriers.Count == 1
                ? new NibrsResponseMatch(record, carriers[0], NibrsLineHalf.Unknown)
                : new NibrsResponseMatch(record, null, NibrsLineHalf.Unknown));
        }
        return matches;
    }

    /// <summary>Whether an item's lines carry any of <paramref name="numbers"/> (an incident or transaction number as returned).</summary>
    internal static bool CarriesAny(NibrsSubmissionItem item, IReadOnlySet<string> numbers) =>
        numbers.Count > 0 && NumbersOf(item).Overlaps(numbers);

    /// <summary>The incident or transaction numbers an item's lines carry: its report's, its D's (the accepted one), the zero report's.</summary>
    private static HashSet<string> NumbersOf(NibrsSubmissionItem item)
    {
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        if (item.ReportNumber is { } report)
            numbers.Add(report);
        if (item.DeleteNumber is { } delete)
            numbers.Add(delete);
        if (item.Action == NibrsSubmissionAction.ZeroReport)
            numbers.Add(NibrsSegmentLayouts.ZeroReport.IncidentNumber);
        return numbers;
    }

    private static DomainException Mismatch(string why) =>
        new("nibrs.submission.response-mismatch", $"This response is not this submission's: {why} Nothing was recorded.");
}

/// <summary>What the response requests share.</summary>
internal static class NibrsSubmissionResponseSupport
{
    /// <summary>A response of another submission, or none: the "not found" the classifier recognises.</summary>
    public const string ResponseNotFound = "Response not found.";

    /// <summary>Only a sent or closed submission has responses (a later FBI error can follow the state's acceptance, D15).</summary>
    public static void EnsureAnswerable(NibrsSubmission submission)
    {
        if (submission.Status is not (NibrsSubmissionStatus.Sent or NibrsSubmissionStatus.Closed))
            throw new DomainException("nibrs.submission.wrong-status", "Only a sent submission has responses and outcomes.");
    }

    /// <summary>The submission's loaded Error Data Sets with their ending record, not removed.</summary>
    public static IQueryable<NibrsSubmissionResponse> EndingResponseQuery(IApplicationDbContext db, NibrsSubmission submission) =>
        db.NibrsSubmissionResponses.Where(r => r.SubmissionId == submission.Id && r.AgencyId == submission.AgencyId && r.RemovedAtUtc == null
                                               && r.Kind == NibrsSubmissionResponseKind.ErrorDataSet && r.HasEndingRecord);
}

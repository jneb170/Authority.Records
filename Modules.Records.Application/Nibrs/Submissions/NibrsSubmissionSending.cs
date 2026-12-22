using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// The file of a prepared or sent submission, exactly as stored (roadmap 1.15, "Sending"; D24), for the clerk to upload in the
/// state program's portal (D13: the system sends nothing). The first download sets <see cref="NibrsSubmission.FileDownloadedAtUtc"/>
/// (D17: from then on the file may be at the state though nobody recorded it). The file is the agency's whole report for the
/// month and holds the reportable data of every record in it, juvenile, sensitive and internal records included (no names), so
/// it is audited as an export naming every record it draws from: each written item's source and the arrests and citations
/// behind its arrestees (D23), which puts a restricted one in the restricted-open log too. A held report is not in the file
/// and is not named. A file that would name more records than one audit row holds (<c>AuditBehavior.MaxSubjects</c>) is
/// refused before its download is recorded (<c>nibrs.submission.too-many-records</c>), as other exports refuse over their cap,
/// so no record in it goes unnamed (owner ruling on #661, question 2). <c>nibrs.submit</c>, agency-wide only. A submission of
/// another agency, or none, is not found; one with no file (every report held), or not prepared, is refused by the domain, and
/// one not sent yet that holds a record a court order removed here (<c>nibrs.submission.not-sendable</c>).
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Export, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record GetNibrsSubmissionFileQuery(Guid SubmissionId) : IRequest<NibrsSubmissionFileDto>;

/// <summary>A submission's file as stored: <c>text/plain</c>, ASCII, lines ended by CR LF (D9).</summary>
/// <param name="FirstDownload">This download was the file's first (D17).</param>
public sealed record NibrsSubmissionFileDto(
    Guid SubmissionId,
    string FileName,
    [property: AuditRedact(AuditMask.Omit)] byte[] Content,
    string Sha256,
    int LineCount,
    bool FirstDownload) : IAuditSubjects
{
    /// <summary>The records the file draws from (D23); not part of the file, and never serialized (not public).</summary>
    internal IReadOnlyList<AuditSubject> DrawnFrom { get; init; } = [];

    /// <summary>The submission and every record the file draws from, for the export's audit row (roadmap 1.4, D12; 1.3, D22).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.NibrsSubmission, SubmissionId), .. DrawnFrom];
}

/// <summary>
/// Records that the clerk sent the prepared file to the state program (D13): on <paramref name="SentOn"/>, the agency's date,
/// not after today, nor before the month it reports or the agency's date it was prepared on, with the state's batch reference
/// if any. The submission is then immutable (D1) and every written item waits for its outcome (D16). <c>nibrs.submit</c>,
/// agency-wide only.
/// </summary>
/// <param name="StateReference">The state's reference for the batch, optional, up to 50 characters.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record RecordNibrsSubmissionSentCommand(Guid SubmissionId, DateOnly SentOn, string? StateReference = null) : IRequest
{
    /// <summary>Never prints the state's reference, typed by a clerk with no format check: a log line that quotes the request quotes this.</summary>
    public override string ToString() =>
        $"{nameof(RecordNibrsSubmissionSentCommand)} {{ SubmissionId = {SubmissionId}, SentOn = {SentOn:yyyy-MM-dd} }}";
}

/// <summary>
/// Withdraws a sent submission the state never received or processed (D16): allowed while no response is loaded and no outcome
/// has reached a report state (an outcome recorded by hand goes with it, with the error numbers recorded beside it). Its
/// written items become <see cref="NibrsSubmissionOutcome.Withdrawn"/> and their reports are due again. <c>nibrs.submit</c>,
/// agency-wide only.
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record WithdrawNibrsSubmissionCommand(Guid SubmissionId) : IRequest;

/// <summary>
/// One written item's outcome recorded by the clerk (D13), for an answer not in the FBI's layout, not received electronically,
/// or that cannot say which half of a replacement failed: accepted or accepted with warnings (recorded on the report's state,
/// D14: a first report or replacement as the file held it, then the record's current report applied; a delete as deleted),
/// rejected with the state's error numbers (the report state is left as it is; a rejection of a report already accepted is
/// D15's, and the report state stays accepted), or <see cref="NibrsSubmissionOutcome.Resolved"/> for a rejection that needed
/// no change (D15). The same outcome again changes nothing, though a rejection recorded again keeps the error numbers not yet
/// kept (at most 20 a report, <c>nibrs.submission.too-many-errors</c> beyond). <c>nibrs.submit</c>, agency-wide only. A refusal
/// names the submission; a success's rows name the item's source record.
/// </summary>
/// <param name="Errors">The state's error numbers for a rejection (at least one; 056 or 759 lets the clerk then record the state's copy).</param>
/// <param name="AnsweredOn">The date the state answered, the agency's, not after today nor before the file was sent; today if not given.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record RecordNibrsSubmissionOutcomeCommand(
    Guid SubmissionId,
    Guid ItemId,
    NibrsSubmissionOutcome Outcome,
    IReadOnlyList<string>? Errors = null,
    DateOnly? AnsweredOn = null) : IRequest<NibrsSubmissionItemOutcomeDto>;

/// <summary>
/// Records that the state holds a copy of a first report it refused as a duplicate (056 or 759, "Responses"): a withdrawn file
/// that arrived after all, the previous RMS, a portal entry. The report state keeps the keys sent and no projection
/// (<see cref="NibrsReportState.RecordStateCopy"/>), so the report is changed since acceptance ("The state holds a copy this
/// agency did not record: replace it") and the next submission sends a D and the whole report (D4). Only for a rejected first
/// report whose errors include 056 or 759 (<c>nibrs.submission.not-duplicate</c> otherwise), not one rejected after the state
/// accepted it (D15: the copy it holds is the one recorded, <c>nibrs.report.copy-on-file</c>); a rejection the clerk marked
/// resolved still counts. Recorded again, it changes nothing (D16). <c>nibrs.submit</c>, agency-wide only.
/// </summary>
/// <param name="ReceivedOn">The date the state's answer was received, the agency's, not after today nor before the file was sent; today if not given.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record RecordNibrsStateCopyCommand(Guid SubmissionId, Guid ItemId, DateOnly? ReceivedOn = null) : IRequest<NibrsSubmissionItemOutcomeDto>;

/// <summary>An item's outcome as recorded, and whether it has reached the report's state (D14).</summary>
public sealed record NibrsSubmissionItemOutcomeDto(
    Guid SubmissionId,
    Guid ItemId,
    NibrsReportSourceKind? SourceKind,
    Guid? SourceId,
    long? SourceRecordNumber,
    NibrsSubmissionOutcome Outcome,
    bool RejectedAfterAcceptance,
    bool ReportStateUpdated,
    NibrsSubmissionStatus SubmissionStatus) : IAuditSubjects
{
    /// <summary>The item's source record, for the change's row when it wrote no change row of its own; the zero report names its submission.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => SourceKind is { } kind && SourceId is { } id
        ? [new AuditSubject(AuditSubjects.FromOwnerType(kind.ToString()), id, SourceRecordNumber)]
        : [AuditSubject.ById(AuditSubjects.NibrsSubmission, SubmissionId)];

    internal static NibrsSubmissionItemOutcomeDto From(NibrsSubmission submission, Guid itemId)
    {
        var item = submission.Items.Single(i => i.Id == itemId);
        return new NibrsSubmissionItemOutcomeDto(
            submission.Id, item.Id, item.SourceKind, item.SourceId, item.SourceRecordNumber, item.Outcome, item.RejectedAfterAcceptance,
            item.ReportStateUpdatedAtUtc is not null, submission.Status);
    }
}

public sealed class GetNibrsSubmissionFileValidator : AbstractValidator<GetNibrsSubmissionFileQuery>
{
    public GetNibrsSubmissionFileValidator() => RuleFor(x => x.SubmissionId).NotEmpty();
}

public sealed class RecordNibrsSubmissionSentValidator : AbstractValidator<RecordNibrsSubmissionSentCommand>
{
    public RecordNibrsSubmissionSentValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.SentOn)
            .NotEmpty().WithMessage("Enter the date the file was sent.")
            .Must(on => on <= DateOnly.FromDateTime(clock.Now)).WithMessage("The date the file was sent can't be after today.");
        RuleFor(x => x.StateReference).MaximumLength(NibrsSubmission.StateReferenceMaxLength)
            .WithMessage($"The state's reference is at most {NibrsSubmission.StateReferenceMaxLength} characters.");
    }
}

public sealed class WithdrawNibrsSubmissionValidator : AbstractValidator<WithdrawNibrsSubmissionCommand>
{
    public WithdrawNibrsSubmissionValidator() => RuleFor(x => x.SubmissionId).NotEmpty();
}

public sealed class RecordNibrsSubmissionOutcomeValidator : AbstractValidator<RecordNibrsSubmissionOutcomeCommand>
{
    /// <summary>The most error numbers one outcome records, as many as a held item keeps.</summary>
    public const int MaxErrors = NibrsSubmissionItem.MaxHeldRules;

    public RecordNibrsSubmissionOutcomeValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.Outcome)
            .Must(o => o is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings
                       or NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved)
            .WithMessage("An outcome is accepted, accepted with warnings, rejected, or a rejection resolved.");
        RuleFor(x => x.Errors)
            .Must(e => e is { Count: > 0 })
            .When(x => x.Outcome == NibrsSubmissionOutcome.Rejected)
            .WithMessage("Enter the state's error numbers for a rejection.");
        RuleFor(x => x.Errors)
            .Must(e => e is null || e.Count == 0)
            .When(x => x.Outcome != NibrsSubmissionOutcome.Rejected)
            .WithMessage("Only a rejection carries the state's error numbers.");
        RuleFor(x => x.Errors)
            .Must(e => e is null || e.Count <= MaxErrors)
            .WithMessage($"At most {MaxErrors} error numbers can be recorded for one report.");
        RuleFor(x => x.Errors)
            .Must(e => e is null || e.All(NibrsSubmissionSendingSupport.IsErrorNumber))
            .WithMessage($"An error number is up to {NibrsSubmissionResult.NumberMaxLength} letters, digits and hyphens, such as 056 or T-840.");
        RuleFor(x => x.AnsweredOn)
            .Must(on => on is not { } date || date <= DateOnly.FromDateTime(clock.Now))
            .WithMessage("The date the state answered can't be after today.");
    }
}

public sealed class RecordNibrsStateCopyValidator : AbstractValidator<RecordNibrsStateCopyCommand>
{
    public RecordNibrsStateCopyValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.ReceivedOn)
            .Must(on => on is not { } date || date <= DateOnly.FromDateTime(clock.Now))
            .WithMessage("The date the state answered can't be after today.");
    }
}

public sealed class GetNibrsSubmissionFileHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsSubmissionFileQuery, NibrsSubmissionFileDto>
{
    public async Task<NibrsSubmissionFileDto> Handle(GetNibrsSubmissionFileQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, jurisdictionId, request.SubmissionId, cancellationToken);
        var drawnFrom = NibrsSubmissionSendingSupport.DrawnFrom(submission);
        NibrsSubmissionSendingSupport.EnsureExportNamesFit(drawnFrom.Count);
        if (submission.Status == NibrsSubmissionStatus.Prepared)
            await NibrsSubmissionSendingSupport.EnsureNoCourtOrderHoldsAsync(db, drawnFrom, cancellationToken);
        var first = submission.RecordFileDownloaded(DateTime.UtcNow);
        var file = await db.NibrsSubmissionFiles.AsNoTracking()
                       .SingleOrDefaultAsync(f => f.SubmissionId == submission.Id && f.AgencyId == submission.AgencyId, cancellationToken)
                   ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);
        if (!string.Equals(file.Sha256, submission.FileSha256, StringComparison.Ordinal))
            throw new InvalidDataException("The stored file is not the one this submission wrote.");
        if (first)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another change to the submission first, most likely another clerk's first download: read it afresh and
                // mark this download on what is saved now (a discard since is refused), once.
                db.DetachAllTracked();
                submission = await NibrsSubmissionSendingSupport.LoadAsync(db, jurisdictionId, request.SubmissionId, cancellationToken);
                first = submission.RecordFileDownloaded(DateTime.UtcNow);
                if (first)
                    await db.SaveChangesAsync(cancellationToken);
            }
        }

        return new NibrsSubmissionFileDto(submission.Id, file.FileName, file.Content, file.Sha256, file.LineCount, first)
        {
            DrawnFrom = drawnFrom,
        };
    }
}

public sealed class RecordNibrsSubmissionSentHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<RecordNibrsSubmissionSentCommand>
{
    public async Task Handle(RecordNibrsSubmissionSentCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        var settings = await AgencyNibrsSettings.GetAsync(db, submission.AgencyId, cancellationToken);
        var now = DateTime.UtcNow;

        // The domain holds the date to the earliest local date of the preparation anywhere; the agency's own date is known here.
        // A date before the month reported is the domain's refusal, which says so.
        if (submission.Status == NibrsSubmissionStatus.Prepared && submission.PreparedAtUtc is { } prepared
            && request.SentOn >= submission.ReportingMonthStart && request.SentOn < settings.Today(prepared))
            throw new DomainException("nibrs.submission.sent-before-prepared", "The date the file was sent can't be before it was prepared.");

        // A file downloaded before the record came to be held may be at the state already, and what happened can be recorded (D17).
        if (submission is { Status: NibrsSubmissionStatus.Prepared, FileDownloadedAtUtc: null })
            await NibrsSubmissionSendingSupport.EnsureNoCourtOrderHoldsAsync(db, NibrsSubmissionSendingSupport.DrawnFrom(submission), cancellationToken);

        submission.RecordSent(request.SentOn, settings.Today(now), request.StateReference, modification.UserId, now);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class WithdrawNibrsSubmissionHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<WithdrawNibrsSubmissionCommand>
{
    public async Task Handle(WithdrawNibrsSubmissionCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        submission.Withdraw(modification.UserId, DateTime.UtcNow);

        // An outcome recorded by hand goes with the withdrawal (D16), and so do the error numbers kept with it: withdrawn only
        // while no response is loaded, so every result line of the submission was recorded by hand.
        var recorded = await db.NibrsSubmissionResults
            .Where(r => r.SubmissionId == submission.Id && r.ResponseId == null)
            .ToListAsync(cancellationToken);
        db.NibrsSubmissionResults.RemoveRange(recorded);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class RecordNibrsSubmissionOutcomeHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<RecordNibrsSubmissionOutcomeCommand, NibrsSubmissionItemOutcomeDto>
{
    public async Task<NibrsSubmissionItemOutcomeDto> Handle(RecordNibrsSubmissionOutcomeCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        var settings = await AgencyNibrsSettings.GetAsync(db, submission.AgencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = settings.Today(now);
        var answeredOn = NibrsSubmissionSendingSupport.AnsweredOn(submission, request.AnsweredOn, today);
        var userId = modification.UserId;

        var write = NibrsReportStateWrite.Unchanged;
        if (request.Outcome == NibrsSubmissionOutcome.Resolved)
        {
            // Resolved again changes nothing, as any outcome recorded again does.
            if (submission.Items.FirstOrDefault(i => i.Id == request.ItemId)?.Outcome != NibrsSubmissionOutcome.Resolved)
                submission.ResolveRejection(request.ItemId, now);
        }
        else
        {
            submission.RecordOutcome(request.ItemId, request.Outcome, response: null, now);
        }

        if (request.Outcome == NibrsSubmissionOutcome.Rejected)
        {
            // The state's numbers, kept as result lines recorded by hand (no response): the state copy's check reads them, and
            // the item's and the work queue's views will show them (PR 6).
            // A rejection recorded again (or one resolved) changes no outcome, but a number not kept yet is added, so a 056
            // entered on a second try still lets the clerk record the state's copy; the same numbers again change nothing.
            var item = submission.Items.Single(i => i.Id == request.ItemId);
            var kept = await db.NibrsSubmissionResults.AsNoTracking()
                .Where(r => r.SubmissionId == submission.Id && r.ItemId == item.Id && r.Kind == NibrsSubmissionResultKind.Error)
                .Select(r => r.Number)
                .ToListAsync(cancellationToken);
            var added = request.Errors!.Select(e => e.Trim().ToUpperInvariant()).Distinct().Except(kept, StringComparer.Ordinal).ToList();
            if (kept.Count + added.Count > RecordNibrsSubmissionOutcomeValidator.MaxErrors)
            {
                throw new DomainException("nibrs.submission.too-many-errors",
                    $"At most {RecordNibrsSubmissionOutcomeValidator.MaxErrors} error numbers are kept for one report, and {kept.Count} are kept already.");
            }
            foreach (var number in added)
            {
                db.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(
                    submission, response: null, item, NibrsSubmissionResultKind.Error, number, segmentLevel: null, dataElement: null,
                    valueInError: null, message: null, submissionRecordNumber: null, returnedNumber: null, responseLine: null, now));
            }
        }

        // An acceptance reaches the report's state (D14), also when it was recorded before and did not reach it.
        var outcome = submission.Items.Single(i => i.Id == request.ItemId).Outcome;
        if ((outcome is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings)
            && (request.Outcome is NibrsSubmissionOutcome.Accepted or NibrsSubmissionOutcome.AcceptedWithWarnings))
        {
            write = await NibrsSubmissionOutcomes.RecordAcceptanceAsync(db, submission, request.ItemId, answeredOn, today, userId, now, cancellationToken);
        }

        await NibrsSubmissionSendingSupport.SaveAsync(db, submission, request.ItemId, write, cancellationToken);
        return NibrsSubmissionItemOutcomeDto.From(submission, request.ItemId);
    }
}

public sealed class RecordNibrsStateCopyHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<RecordNibrsStateCopyCommand, NibrsSubmissionItemOutcomeDto>
{
    /// <summary>The FBI's errors for a report the state already holds under its number: a duplicate incident (056) or arrestee (759).</summary>
    public static readonly IReadOnlySet<string> DuplicateErrors = new HashSet<string>(StringComparer.Ordinal) { "056", "759" };

    public async Task<NibrsSubmissionItemOutcomeDto> Handle(RecordNibrsStateCopyCommand request, CancellationToken cancellationToken)
    {
        var submission = await NibrsSubmissionSendingSupport.LoadAsync(db, tenant.GetJurisdictionId(), request.SubmissionId, cancellationToken);
        if (submission.Status is not (NibrsSubmissionStatus.Sent or NibrsSubmissionStatus.Closed))
            throw new DomainException("nibrs.submission.wrong-status", "Only a sent submission has the state's answers.");
        var item = submission.Items.FirstOrDefault(i => i.Id == request.ItemId)
                   ?? throw new DomainException(NibrsSubmission.ItemNotFoundCode, "That report is not in this submission.");
        if (item.Held)
            throw new DomainException("nibrs.submission.item-held", "That report was held out of the file, so the state has no outcome for it.");
        // A rejection the clerk marked resolved is still a rejection: the copy it names can still be recorded.
        if (item.Action != NibrsSubmissionAction.Report
            || item.Outcome is not (NibrsSubmissionOutcome.Rejected or NibrsSubmissionOutcome.Resolved))
        {
            throw new DomainException("nibrs.submission.not-duplicate",
                "The state holds a copy only of a first report it rejected as a duplicate (error 056 or 759).");
        }

        var numbers = await db.NibrsSubmissionResults.AsNoTracking()
            .Where(r => r.SubmissionId == submission.Id && r.ItemId == item.Id && r.Kind == NibrsSubmissionResultKind.Error)
            .Select(r => r.Number)
            .ToListAsync(cancellationToken);
        if (!numbers.Any(DuplicateErrors.Contains))
        {
            throw new DomainException("nibrs.submission.not-duplicate",
                "The state holds a copy only of a first report it rejected as a duplicate (error 056 or 759).");
        }

        var settings = await AgencyNibrsSettings.GetAsync(db, submission.AgencyId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = settings.Today(now);
        var receivedOn = NibrsSubmissionSendingSupport.AnsweredOn(submission, request.ReceivedOn, today);
        var write = await NibrsSubmissionOutcomes.RecordStateCopyAsync(db, submission, item.Id, receivedOn, today, modification.UserId, now, cancellationToken);

        await NibrsSubmissionSendingSupport.SaveAsync(db, submission, item.Id, write, cancellationToken);
        return NibrsSubmissionItemOutcomeDto.From(submission, item.Id);
    }
}

/// <summary>What the sending requests share.</summary>
internal static class NibrsSubmissionSendingSupport
{
    /// <summary>The caller's agency's submission, tracked with its items; another agency's, or none, is not found.</summary>
    public static async Task<NibrsSubmission> LoadAsync(IApplicationDbContext db, Guid jurisdictionId, Guid submissionId, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        return await db.NibrsSubmissions
                   .SingleOrDefaultAsync(s => s.Id == submissionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken)
               ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);
    }

    /// <summary>
    /// The date the state answered: as given, or the agency's today; not after today (the domain and the validator) nor before
    /// the file was sent.
    /// </summary>
    public static DateOnly AnsweredOn(NibrsSubmission submission, DateOnly? given, DateOnly agencyToday)
    {
        var on = given ?? agencyToday;
        if (on > agencyToday)
            throw new DomainException("nibrs.submission.answered-future", "The date the state answered can't be after today.");
        if (submission.SentOn is { } sent && on < sent)
            throw new DomainException("nibrs.submission.answered-before-sent", "The date the state answered can't be before the file was sent.");
        return on;
    }

    /// <summary>
    /// Refuses a prepared file that holds a record held for a court order (roadmap 1.20, D29): the backup that brought the record
    /// back had the file made and not sent. It says no more than that, because whoever sends reports may not see the record.
    /// </summary>
    public static async Task EnsureNoCourtOrderHoldsAsync(
        IApplicationDbContext db, IReadOnlyCollection<AuditSubject> drawnFrom, CancellationToken cancellationToken)
    {
        var records = drawnFrom.Select(s => s.RecordId).OfType<Guid>().Distinct().ToList();
        if ((await db.NotHeldForCourtOrderAsync(records, cancellationToken)).Count < records.Count)
            throw new DomainException("nibrs.submission.not-sendable",
                "This file holds a report that can no longer be sent. Discard this submission and prepare the month again.");
    }

    /// <summary>An error number as the state gives it: letters, digits and hyphens, such as 056 or T-840.</summary>
    public static bool IsErrorNumber(string? number)
    {
        var trimmed = number?.Trim();
        return !string.IsNullOrEmpty(trimmed) && trimmed.Length <= NibrsSubmissionResult.NumberMaxLength
               && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    }

    /// <summary>
    /// Saves the submission and the report state together. When a first report state was added and the unique index on the
    /// agency, source and report type refused it, another recorded the report's first state meanwhile: answered as a stale
    /// read is (409 <c>concurrency</c>), so the clerk reloads and records again, which is then idempotent (D16).
    /// </summary>
    public static Task SaveAsync(
        IApplicationDbContext db, NibrsSubmission submission, Guid itemId, NibrsReportStateWrite write, CancellationToken cancellationToken) =>
        SaveAsync(db, submission, write.FirstRow ? [itemId] : [], cancellationToken);

    /// <summary>As above, for several items whose first report state was added (<paramref name="firstRowItems"/>).</summary>
    public static async Task SaveAsync(
        IApplicationDbContext db, NibrsSubmission submission, IReadOnlyCollection<Guid> firstRowItems, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (firstRowItems.Count > 0 && ex is not DbUpdateConcurrencyException)
        {
            foreach (var itemId in firstRowItems)
            {
                if (await NibrsSubmissionOutcomes.ReportStateExistsAsync(db, submission, itemId, cancellationToken))
                    throw new RecordVersionConflictException("NIBRS report");
            }
            throw;
        }
    }

    /// <summary>
    /// Refuses an export that would name more records than one audit row holds (<c>AuditBehavior.MaxSubjects</c>, with the
    /// submission itself), as other exports refuse over their cap rather than cut: a record left unnamed would be an open with
    /// no trail, restricted ones included (owner ruling on #661, question 2).
    /// </summary>
    /// <param name="records">The records the file draws from, the submission aside.</param>
    public static void EnsureExportNamesFit(int records, int max = AuditBehavior<object, object>.MaxSubjects)
    {
        if (records + 1 > max)
        {
            throw new DomainException("nibrs.submission.too-many-records", string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"This download would name {records:N0} records, more than the {max - 1:N0} one export's audit can name, so it is refused: every record it holds must be named."));
        }
    }

    /// <summary>
    /// Every record the file draws from (D23): each written item's source, by its kind, id and number, and the arrests and
    /// citations behind its arrestees. Held items are not in the file; the zero report draws on no record.
    /// </summary>
    /// <param name="include">The written items to name; every one when not given.</param>
    public static IReadOnlyList<AuditSubject> DrawnFrom(NibrsSubmission submission, Func<NibrsSubmissionItem, bool>? include = null)
    {
        var subjects = new List<AuditSubject>();
        var named = new HashSet<(string, Guid)>();
        foreach (var item in submission.Items.Where(i => !i.Held && (include is null || include(i))).OrderBy(i => i.DeleteLine ?? i.FirstLine).ThenBy(i => i.Id))
        {
            if (item.SourceKind is { } kind && item.SourceId is { } id)
            {
                var type = AuditSubjects.FromOwnerType(kind.ToString());
                if (named.Add((type, id)))
                    subjects.Add(new AuditSubject(type, id, item.SourceRecordNumber));
            }
            foreach (var record in item.ContributingRecordList)
            {
                var type = AuditSubjects.FromOwnerType(record.Kind.ToString());
                if (named.Add((type, record.Id)))
                    subjects.Add(AuditSubject.ById(type, record.Id));
            }
        }
        return subjects;
    }
}

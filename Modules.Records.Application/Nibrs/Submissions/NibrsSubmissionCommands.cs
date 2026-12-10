using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>
/// Asks for a month's NIBRS submission (roadmap 1.15, "What a month's submission carries"; D17, D18, D20): checks the
/// month (from the agency's first NIBRS month to its current month), the ORI (the factory) and that no other submission is
/// unsent, creates the submission <see cref="NibrsSubmissionStatus.Preparing"/> and returns its id at once;
/// <c>NibrsSubmissionWorker</c> builds it in the background. A <see cref="NibrsSubmissionStatus.Prepared"/> submission whose
/// file was never downloaded is discarded in the same save (D17), and so is a <see cref="NibrsSubmissionStatus.Failed"/> one
/// of the same month (owner ruling 6 on #634): each discard is its own change row. A zero report asked for when the month
/// has a report is refused up front (<c>nibrs.submission.zero-report-not-allowed</c>, D20). <c>nibrs.submit</c>, agency-wide
/// only (D23). A preparation creates a submission, so it counts against a demo account's create quota
/// (<see cref="IRateLimitedCommand"/>; the owner's answer on #664, question 3), as the demo
/// grants <c>nibrs.submit</c> to its Supervisor.
/// </summary>
/// <param name="ZeroReport">Write a zero report if nothing happened in the month (D20).</param>
/// <param name="Include">Reports the last preparation listed rather than took, added by name (D3 (f)): kept on the submission.</param>
/// <param name="IncludeRejectedFrom">An earlier sent submission whose rejected items are all added (D3 (f)): kept on the submission.</param>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change)]
public sealed record PrepareNibrsSubmissionCommand(
    int Year,
    int Month,
    bool ZeroReport = false,
    IReadOnlyList<NibrsReportSource>? Include = null,
    Guid? IncludeRejectedFrom = null) : IRequest<Guid>, IRateLimitedCommand, IAuditSubjectSource
{
    /// <summary>
    /// The records the request names, from the request alone (roadmap 1.4, #500): the earlier submission whose rejected items
    /// it adds, and the reports it adds by name, at most <see cref="AuditSubjects.MaxNamedByRequest"/> of each kind, as any
    /// request naming records (the submission keeps them all, and the file's export names every record it draws from). A
    /// month asked for with neither names no record: the new submission's own change row names it.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        // A null entry is the validator's to refuse; the audit row of that refusal still names the rest.
        var include = (Include ?? []).OfType<NibrsReportSource>().ToList();
        return
        [
            .. AuditSubjects.ByIds(AuditSubjects.NibrsSubmission, IncludeRejectedFrom is { } from ? new[] { from } : null),
            .. AuditSubjects.ByIds(AuditSubjects.Incident, include.Where(s => s.Kind == NibrsReportSourceKind.Incident).Select(s => s.Id)),
            .. AuditSubjects.ByIds(AuditSubjects.Arrest, include.Where(s => s.Kind == NibrsReportSourceKind.Arrest).Select(s => s.Id)),
            .. AuditSubjects.ByIds(AuditSubjects.Citation, include.Where(s => s.Kind == NibrsReportSourceKind.Citation).Select(s => s.Id)),
        ];
    }
}

/// <summary>
/// Discards a prepared or failed submission, never sent (D17): a prepared one whose file was downloaded only when
/// <paramref name="ConfirmedNotUploaded"/> says it was not uploaded to the state (<c>nibrs.submission.unsent-file-downloaded</c>
/// otherwise); a sent one is refused (<c>nibrs.submission.wrong-status</c>). Its reports are due again at the next
/// preparation. <c>nibrs.submit</c>, agency-wide only (D23).
/// </summary>
[ScopeCheckedInHandler(NibrsSubmissionCommandSupport.AgencyWide)]
[RequiresPermission(Permissions.NibrsSubmit)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NibrsSubmission, SubjectKey = nameof(SubmissionId))]
public sealed record DiscardNibrsSubmissionCommand(Guid SubmissionId, bool ConfirmedNotUploaded = false) : IRequest;

public sealed class PrepareNibrsSubmissionValidator : AbstractValidator<PrepareNibrsSubmissionCommand>
{
    public PrepareNibrsSubmissionValidator()
    {
        RuleFor(x => x.Month).InclusiveBetween(1, 12).WithMessage("The month is 1 to 12.");
        // The month's last day and the day after it are read, as the due counts read them.
        RuleFor(x => x.Year).InclusiveBetween(NibrsSubmission.FirstReportingYear, DateOnly.MaxValue.Year - 1)
            .WithMessage($"The year is {NibrsSubmission.FirstReportingYear} to {DateOnly.MaxValue.Year - 1}.");
        RuleFor(x => x.Include)
            .Must(i => i is null || i.Count <= NibrsSubmission.MaxIncludedReports)
            .WithMessage($"At most {NibrsSubmission.MaxIncludedReports} reports can be added to one preparation by name.");
        RuleFor(x => x.Include)
            .Must(i => i is null || i.All(s => s is not null))
            .WithMessage("Name each report added by its kind and id.");
        RuleForEach(x => x.Include).ChildRules(source =>
        {
            source.RuleFor(s => s.Kind).IsInEnum().WithMessage("A report added is an incident, an arrest or a citation.");
            source.RuleFor(s => s.Id).NotEmpty().WithMessage("Name each report added by its id.");
        });
        RuleFor(x => x.IncludeRejectedFrom).Must(id => id != Guid.Empty)
            .WithMessage("Name the submission whose rejected reports are added by its id.");
    }
}

public sealed class DiscardNibrsSubmissionValidator : AbstractValidator<DiscardNibrsSubmissionCommand>
{
    public DiscardNibrsSubmissionValidator()
    {
        RuleFor(x => x.SubmissionId).NotEmpty();
    }
}

public sealed class PrepareNibrsSubmissionHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<PrepareNibrsSubmissionCommand, Guid>
{
    public async Task<Guid> Handle(PrepareNibrsSubmissionCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = db.Access.AgencyId;
        var userId = modification.UserId;
        var now = DateTime.UtcNow;
        var settings = await NibrsSubmissionSettings.ReadAsync(db, agencyId, cancellationToken);
        var today = settings.Today(now);

        // The month: from the agency's first NIBRS month (D21) to its current month.
        if (settings.StartMonth is not { } start)
        {
            throw new DomainException("nibrs.submission.start-month-unset",
                "Set the agency's first NIBRS month (NibrsSubmissionStartMonth) before preparing a submission.");
        }
        var monthStart = new DateOnly(request.Year, request.Month, 1);
        if (monthStart < start || monthStart > new DateOnly(today.Year, today.Month, 1))
        {
            throw new DomainException("nibrs.submission.month-out-of-range",
                $"The month to report is from the agency's first NIBRS month ({NibrsSettings.StartMonth(start)}) to the current month.");
        }

        // D3 (f): the rejected items are added from a submission of this agency the state answered or is answering.
        if (request.IncludeRejectedFrom is { } from
            && !await db.NibrsSubmissions.AsNoTracking().AnyAsync(
                s => s.Id == from && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId
                     && (s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed),
                cancellationToken))
        {
            throw new DomainException("nibrs.submission.include-from-not-sent",
                "Rejected reports are added from a submission of this agency that was sent to the state.");
        }

        // D17: one unsent submission per agency. One preparing is waited for; one prepared and never downloaded is
        // replaced (once downloaded, the domain refuses: record it as sent, or discard it confirming it was not uploaded);
        // a failed one of this month is replaced too (owner ruling 6 on #634). Each discard is in this save.
        var unsent = await db.NibrsSubmissions
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId
                        && (s.Status == NibrsSubmissionStatus.Preparing || s.Status == NibrsSubmissionStatus.Prepared
                            || (s.Status == NibrsSubmissionStatus.Failed && s.ReportingYear == request.Year && s.ReportingMonth == request.Month)))
            .ToListAsync(cancellationToken);
        if (unsent.Any(s => s.Status == NibrsSubmissionStatus.Preparing))
            throw NibrsSubmissionCommandSupport.InProgress();
        foreach (var earlier in unsent)
            earlier.Discard(userId, confirmedNotUploaded: false, now);

        // D20: a zero report is refused up front when the month has a report, due or at the state, read as the agency's.
        if (request.ZeroReport)
        {
            string? conflict;
            using (SystemAccess.Begin())
            {
                var window = NibrsDueWindow.For(start, request.Year, request.Month, today);
                conflict = await NibrsDueReports.ZeroReportConflictDueAsync(db, jurisdictionId, agencyId, settings, window, cancellationToken)
                           ?? await NibrsDueReports.ZeroReportConflictAtStateAsync(
                               db, jurisdictionId, agencyId, window.MonthStart, window.MonthEnd, cancellationToken);
            }
            if (conflict is not null)
                throw new DomainException("nibrs.submission.zero-report-not-allowed", conflict);
        }

        // PR 3's note: the 0088 form when the setting is Yes or a submission already binds the agency to it (D8). A prepared
        // one discarded above cannot have left the setting No: the setting's own check refuses No while it exists.
        var cargoTheft = settings.Nibrs.ReportsCargoTheft || await NibrsSubmissionFacts.CargoTheftLockedAsync(db, agencyId, cancellationToken);
        var sequence = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.AgencyId == agencyId)
            .Select(s => (int?)s.Sequence)
            .MaxAsync(cancellationToken) ?? 0;
        var submission = new NibrsSubmissionFactory().Prepare(
            jurisdictionId, agencyId, request.Year, request.Month, sequence + 1, settings.State.NibrsSubmissionFormat, settings.Ori,
            cargoTheft, request.ZeroReport, today, userId, request.Include, request.IncludeRejectedFrom);
        db.NibrsSubmissions.Add(submission);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two preparations at once: the filtered unique index (IX_NibrsSubmissions_AgencyId_Unsent) or the agency's
            // running number refused the second, or a prepared one changed under its discard. Its discards went with it.
            // Read afresh, the refusal a new request would get: a downloaded file first (D17), then one in progress.
            var unsentNow = await UnsentNowAsync(jurisdictionId, agencyId, cancellationToken);
            if (unsentNow.Any(s => s.Status == NibrsSubmissionStatus.Prepared && s.Downloaded))
                throw NibrsSubmission.UnsentFileDownloaded();
            if (unsentNow.Count > 0)
                throw NibrsSubmissionCommandSupport.InProgress();
            throw;
        }

        return submission.Id;
    }

    /// <summary>The agency's unsent submissions saved now, read afresh after a refused save.</summary>
    private async Task<List<(NibrsSubmissionStatus Status, bool Downloaded)>> UnsentNowAsync(
        Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        db.DetachAllTracked();
        var rows = await db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId
                        && (s.Status == NibrsSubmissionStatus.Preparing || s.Status == NibrsSubmissionStatus.Prepared))
            .Select(s => new { s.Status, Downloaded = s.FileDownloadedAtUtc != null })
            .ToListAsync(cancellationToken);
        return rows.Select(r => (r.Status, r.Downloaded)).ToList();
    }
}

public sealed class DiscardNibrsSubmissionHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext modification)
    : IRequestHandler<DiscardNibrsSubmissionCommand>
{
    public async Task Handle(DiscardNibrsSubmissionCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = db.Access.AgencyId;
        var submission = await db.NibrsSubmissions
            .SingleOrDefaultAsync(s => s.Id == request.SubmissionId && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(NibrsSubmissionCommandSupport.NotFound);
        submission.Discard(modification.UserId, request.ConfirmedNotUploaded, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>What the submission requests share.</summary>
public static class NibrsSubmissionCommandSupport
{
    /// <summary>The <c>[ScopeCheckedInHandler]</c> reason of every <c>nibrs.submit</c> request (D23).</summary>
    public const string AgencyWide =
        "nibrs.submit is held agency-wide only (PermissionScopes.AgencyWideOnly): it acts on the agency's whole monthly submission, every record in it included.";

    /// <summary>A submission of another agency, or none: the same answer (the "not found" the classifier recognises).</summary>
    public const string NotFound = "Submission not found.";

    public static DomainException InProgress() => new("nibrs.submission.in-progress",
        "A submission is being prepared for this agency. Wait for it to finish, then prepare again.");
}

using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// Records that the state program accepted a record's NIBRS report as shown (roadmap 1.2, specification section 5), for a
/// report keyed into the state's portal (T-1872 lists manual entry as a method) or a correction. A report a submission sent
/// is recorded from the state's answer on the submission's item instead (roadmap 1.15, D14: the report as the file held it),
/// and while one waits at the state for that answer this is refused (D16, <c>nibrs.report.pending-at-state</c>), so a
/// hand-recorded acceptance never races the response. <paramref name="ExpectedFingerprint"/> is the fingerprint of the
/// report the clerk was shown (<see cref="NibrsReportStatusDto.CurrentFingerprint"/>): a change made since is refused with
/// a conflict (409 <c>concurrency</c> over HTTP), so it is not recorded as accepted. Allowed when the check finds errors:
/// the state's edits decide acceptance. Needs <c>nibrs.report</c> and the source's read permission.
/// </summary>
/// <param name="SourceKind">An incident (its Group A report), or the arrest or citation a Group B report is kept under: the apprehension's primary record.</param>
/// <param name="AcceptedOn">The date the state accepted it, not after the agency's today.</param>
/// <param name="Reference">The state's confirmation number, optional, up to 50 characters.</param>
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.Change)]
public sealed record RecordNibrsAcceptanceCommand(
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    string ExpectedFingerprint,
    DateOnly AcceptedOn,
    string? Reference) : IRequest<NibrsReportStatusDto>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.NibrsSource(SourceKind, SourceId)];

    /// <summary>The source record, so a refused acceptance names it (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(SourceKind.ToString()), SourceId)];

    /// <summary>
    /// Never prints the confirmation number, typed by a clerk with no format check (the audit trail scrubs it, #369):
    /// a log line that quotes the request quotes this.
    /// </summary>
    public override string ToString() =>
        $"{nameof(RecordNibrsAcceptanceCommand)} {{ SourceKind = {SourceKind}, SourceId = {SourceId}, AcceptedOn = {AcceptedOn:yyyy-MM-dd} }}";
}

/// <summary>
/// Records that the state program deleted a record's NIBRS report (action D), keyed into the state's portal: from
/// <see cref="NibrsReportStatus.DeletionNeeded"/>, and from <see cref="NibrsReportStatus.Accepted"/> or
/// <see cref="NibrsReportStatus.ChangedSinceAcceptance"/> when the agency withdraws a report for another reason (an
/// incident referred to another agency, User Manual 1.5). A delete a submission sent is recorded from the state's answer
/// on the submission's item (roadmap 1.15, D14), and while a report waits at the state for that answer this is refused
/// (D16, <c>nibrs.report.pending-at-state</c>). Needs <c>nibrs.report</c> and the source's read permission.
/// </summary>
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.Change)]
public sealed record RecordNibrsDeletionCommand(
    NibrsReportSourceKind SourceKind,
    Guid SourceId,
    DateOnly DeletedOn) : IRequest<NibrsReportStatusDto>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.NibrsSource(SourceKind, SourceId)];

    /// <summary>The source record, so a refused deletion names it (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(SourceKind.ToString()), SourceId)];
}

public sealed class RecordNibrsAcceptanceValidator : AbstractValidator<RecordNibrsAcceptanceCommand>
{
    public RecordNibrsAcceptanceValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SourceKind).IsInEnum().WithMessage("Choose an incident, an arrest or a citation.");
        RuleFor(x => x.SourceId).NotEmpty();
        RuleFor(x => x.ExpectedFingerprint)
            .NotEmpty().WithMessage("Send the fingerprint of the report you were shown.")
            .MaximumLength(NibrsReportFingerprint.MaxLength);
        RuleFor(x => x.AcceptedOn)
            .NotEmpty().WithMessage("Enter the date the state accepted the report.")
            .Must(on => on <= DateOnly.FromDateTime(clock.Now)).WithMessage("The date the state accepted the report can't be after today.");
        RuleFor(x => x.Reference).MaximumLength(NibrsReportState.ReferenceMaxLength)
            .WithMessage($"The state's confirmation number is at most {NibrsReportState.ReferenceMaxLength} characters.");
    }
}

public sealed class RecordNibrsDeletionValidator : AbstractValidator<RecordNibrsDeletionCommand>
{
    public RecordNibrsDeletionValidator(IAgencyWallClock clock)
    {
        RuleFor(x => x.SourceKind).IsInEnum().WithMessage("Choose an incident, an arrest or a citation.");
        RuleFor(x => x.SourceId).NotEmpty();
        RuleFor(x => x.DeletedOn)
            .NotEmpty().WithMessage("Enter the date the state deleted the report.")
            .Must(on => on <= DateOnly.FromDateTime(clock.Now)).WithMessage("The date the state deleted the report can't be after today.");
    }
}

public sealed class RecordNibrsAcceptanceHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext modification,
    ICurrentUserContext reader) : IRequestHandler<RecordNibrsAcceptanceCommand, NibrsReportStatusDto>
{
    public async Task<NibrsReportStatusDto> Handle(RecordNibrsAcceptanceCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var source = await NibrsReportCommandSupport.LoadReadableSourceAsync(db, jurisdictionId, request.SourceKind, request.SourceId, reader, cancellationToken);

        // A Group B report is kept under the apprehension's primary record, and whether this record is that one is what
        // the view withholds from a reader who may not open every record of the apprehension (isPrimary): so such a
        // reader is refused before "not reported here" could say it.
        if (request.SourceKind != NibrsReportSourceKind.Incident && !source.OpensEveryRecord)
            throw NibrsReportCommandSupport.MayNotOpenEveryRecord();
        if (source.Current.Report is not { } report)
        {
            var why = source.Current.NotReported;
            throw new DomainException("nibrs.report.not-reported",
                (source.ReasonDetail ? why?.Detail : why?.Neutral) ?? "This record is not reported to NIBRS now.");
        }

        // Recording an acceptance confirms the whole report, and a refusal or a success would tell whoever sent a guessed
        // fingerprint whether the arrestee data it hashes matches: only a reader who may open every record behind it.
        if (!source.OpensEveryRecord)
            throw NibrsReportCommandSupport.MayNotOpenEveryRecord();
        // The same for the property values and drugs it hashes (roadmap 1.10N): only a reader of property.
        if (!source.OpensProperty)
            throw NibrsReportCommandSupport.MayNotReadProperty();
        // D16: a report in a prepared or sent submission waits for the state's answer on that submission's item.
        await NibrsReportCommandSupport.EnsureNotPendingAtStateAsync(db, source.AgencyId, request.SourceKind, request.SourceId, cancellationToken);

        var reportType = NibrsReportState.TypeOf(request.SourceKind);
        var settings = await AgencyNibrsSettings.GetAsync(db, source.AgencyId, cancellationToken);
        var today = settings.Today(DateTime.UtcNow);
        var now = DateTime.UtcNow;

        // One row per source and report type: a report accepted before, or deleted at the state, takes the new acceptance.
        var state = await db.NibrsReportStates
            .FirstOrDefaultAsync(s => s.JurisdictionId == jurisdictionId && s.AgencyId == source.AgencyId
                                      && s.SourceKind == request.SourceKind && s.SourceId == request.SourceId && s.ReportType == reportType,
                cancellationToken);
        var first = state is null;
        if (state is null)
        {
            state = new NibrsReportStateFactory().Accept(
                jurisdictionId, source.AgencyId, request.SourceKind, request.SourceId, source.RecordNumber, report,
                request.ExpectedFingerprint, request.AcceptedOn, request.Reference, today, modification.UserId, now);
            db.NibrsReportStates.Add(state);
        }
        else
        {
            state.RecordAcceptance(report, request.ExpectedFingerprint, request.AcceptedOn, request.Reference, today, modification.UserId, now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (first && ex is not DbUpdateConcurrencyException)
        {
            // Another clerk recorded the first acceptance of this report between our read and our save: the unique index
            // on the agency, source and report type refused ours. Answered as the stale fingerprint is (409 concurrency),
            // so the clerk reloads and sees theirs.
            if (await RowExistsAsync(jurisdictionId, source.AgencyId, request, reportType, cancellationToken))
                throw new RecordVersionConflictException("NIBRS report");
            throw;
        }

        return NibrsReportStatusDto.From(request.SourceKind, request.SourceId, reportType, source.Current, state,
            new NibrsReportDisclosure(Fingerprint: true, ReasonDetail: source.ReasonDetail, Arrestees: true));
    }

    /// <summary>
    /// Whether the report's row is in the database now. The unique index covers every row, so a row hidden only by the
    /// soft-delete filter counts; the read stays in the caller's agency.
    /// </summary>
    private Task<bool> RowExistsAsync(Guid jurisdictionId, Guid agencyId, RecordNibrsAcceptanceCommand request, NibrsReportType reportType,
        CancellationToken cancellationToken) =>
        db.NibrsReportStates.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .AnyAsync(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId && s.SourceKind == request.SourceKind
                           && s.SourceId == request.SourceId && s.ReportType == reportType, cancellationToken);
}

public sealed class RecordNibrsDeletionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext modification) : IRequestHandler<RecordNibrsDeletionCommand, NibrsReportStatusDto>
{
    public async Task<NibrsReportStatusDto> Handle(RecordNibrsDeletionCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;
        var reportType = NibrsReportState.TypeOf(request.SourceKind);

        // The source first, so a record of another agency, or one the caller may not read, is "Incident not found." (a 404
        // over HTTP) rather than a report that was never accepted (a 422): the route names the record, not the report.
        await NibrsReportCommandSupport.EnsureSourceReadableOrDeletedAsync(db, access, jurisdictionId, request.SourceKind, request.SourceId, cancellationToken);

        // The row is the agency's and readable only with its source kind's read permission.
        var state = await db.NibrsReportStates.WhereVisibleTo(access)
                        .FirstOrDefaultAsync(s => s.JurisdictionId == jurisdictionId && s.SourceKind == request.SourceKind
                                                  && s.SourceId == request.SourceId && s.ReportType == reportType, cancellationToken)
                    ?? throw new InvalidOperationException("NIBRS report not found. The state never accepted a report of this record.");

        // D16: a report in a prepared or sent submission waits for the state's answer on that submission's item.
        await NibrsReportCommandSupport.EnsureNotPendingAtStateAsync(db, state.AgencyId, request.SourceKind, request.SourceId, cancellationToken);

        var settings = await AgencyNibrsSettings.GetAsync(db, state.AgencyId, cancellationToken);
        state.RecordDeletion(request.DeletedOn, settings.Today(DateTime.UtcNow), modification.UserId, DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);

        // Neutral: the deletion's answer names no other record and carries no fingerprint.
        var current = await NibrsReportSources.CurrentAsync(db, state, _ => Task.FromResult(settings), cancellationToken);
        return NibrsReportStatusDto.From(request.SourceKind, request.SourceId, reportType, current, state, NibrsReportDisclosure.Neutral);
    }
}

/// <summary>The reads the acceptance and deletion commands share.</summary>
internal static class NibrsReportCommandSupport
{
    /// <summary>The refusal of an acceptance by a caller who may not open every arrest and citation the report draws on.</summary>
    public static UnauthorizedAccessException MayNotOpenEveryRecord() =>
        new("To record that the state accepted this report you need to be able to open every arrest and citation it reports.");

    /// <summary>The refusal of an acceptance of a report that reports property by a caller without <c>property.read</c>.</summary>
    public static UnauthorizedAccessException MayNotReadProperty() =>
        new("To record that the state accepted this report you need to be able to read the property it reports.");

    /// <summary>
    /// Refuses a hand-recorded acceptance or deletion of a report that waits at the state for its outcome (roadmap 1.15, D16):
    /// a written item of a prepared or sent submission with no outcome yet (<see cref="Submissions.NibrsSubmissionFacts.AwaitingOutcome"/>).
    /// The state's answer, from a response or recorded by the clerk on the item, decides; one recorded by hand meanwhile could
    /// record what the state did not do, or make the response's deletion fail (<c>nibrs.report.already-deleted</c>). Also
    /// while the agency has a submission being prepared, whose items are not saved until it is built: an acceptance or
    /// deletion recorded meanwhile would not be in what the preparation read, so the file would send a first report the state
    /// then holds (056) or a delete of a report it deleted. A submission left preparing by a stopped host is built again from
    /// nothing when <c>NibrsSubmissionWorker</c> next runs (D18), or marked failed, which lifts this. Asked after the caller's
    /// reads are checked, so it tells nothing of a record they may not read.
    /// </summary>
    public static async Task EnsureNotPendingAtStateAsync(
        IApplicationDbContext db, Guid agencyId, NibrsReportSourceKind kind, Guid sourceId, CancellationToken cancellationToken)
    {
        if (await Submissions.NibrsSubmissionFacts.AwaitsOutcomeAsync(db, agencyId, kind, sourceId, cancellationToken))
        {
            throw new DomainException("nibrs.report.pending-at-state",
                "This report is in a NIBRS submission waiting for the state's answer. Record the outcome on the submission, or withdraw it if the state never received it.");
        }
        if (await db.NibrsSubmissions.AsNoTracking().AnyAsync(s => s.AgencyId == agencyId && s.Status == NibrsSubmissionStatus.Preparing, cancellationToken))
        {
            throw new DomainException("nibrs.report.pending-at-state",
                "A NIBRS submission is being prepared for this agency. Wait for it to finish, then record this.");
        }
    }

    /// <summary>
    /// Whether <paramref name="access"/> may be given the fingerprint of an incident's report built against
    /// <paramref name="context"/> (roadmap 1.10N, D15): the fingerprint hashes the Property Segments' values, dates and drugs,
    /// so a report that draws on property entries in an official role is for a reader of property only. The offenses' own
    /// answers (None, Unknown, the drug types not seized) are incident data and need nothing more.
    /// </summary>
    public static bool OpensProperty(NibrsCheckContext context, RecordAccess access) =>
        access.CanReadProperty
        || context.Property is not { } entries
        || !entries.Any(e => PropertyInvolvementRoles.OfficialLossTypes.Contains(e.LossType));

    /// <summary>The source record's agency and record number, and its report as it stands.</summary>
    /// <param name="ReasonDetail">The caller may open whatever the detailed not-reported reason names.</param>
    /// <param name="OpensEveryRecord">The caller may open every arrest and citation the report draws on.</param>
    /// <param name="OpensProperty">The caller may read the property the report draws on (<see cref="OpensProperty(NibrsCheckContext, RecordAccess)"/>).</param>
    public sealed record Source(Guid AgencyId, long RecordNumber, NibrsReportAssessment Current, bool ReasonDetail, bool OpensEveryRecord,
        bool OpensProperty = true);

    /// <summary>
    /// Loads the source through the agency filters and <c>WhereVisibleTo</c>, so a record of another agency, or of a
    /// type the caller may not read, is "not found", and builds its report as it stands.
    /// </summary>
    public static async Task<Source> LoadReadableSourceAsync(
        IApplicationDbContext db, Guid jurisdictionId, NibrsReportSourceKind kind, Guid id, ICurrentUserContext reader, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (kind == NibrsReportSourceKind.Incident)
        {
            var incident = await db.Incidents.AsNoTracking().WhereVisibleTo(access)
                               .FirstOrDefaultAsync(i => i.Id == id && i.JurisdictionId == jurisdictionId, cancellationToken)
                           ?? throw new InvalidOperationException("Incident not found.");
            var (context, _, _) = await Incidents.Nibrs.IncidentNibrsContext.BuildWithArrestsAsync(db, incident, cancellationToken);
            // An incident's reasons are its own (voided, a draft, no Group A offense), so the detail names nothing else.
            return new Source(incident.AgencyId, incident.RecordNumber, NibrsReportSources.Assess(incident, context), ReasonDetail: true,
                OpensEveryRecord: context.ArresteeList.All(a => NibrsArresteeViews.CanOpen(a.Apprehension, reader)),
                OpensProperty: OpensProperty(context, access));
        }

        var (agencyId, recordNumber) = kind == NibrsReportSourceKind.Arrest
            ? await db.Arrests.AsNoTracking().WhereVisibleTo(access)
                  .Where(a => a.Id == id && a.JurisdictionId == jurisdictionId)
                  .Select(a => new ValueTuple<Guid, long>(a.AgencyId, a.RecordNumber))
                  .FirstOrDefaultAsync(cancellationToken)
            : await db.Citations.AsNoTracking().WhereVisibleTo(access)
                  .Where(c => c.Id == id && c.JurisdictionId == jurisdictionId)
                  .Select(c => new ValueTuple<Guid, long>(c.AgencyId, c.RecordNumber))
                  .FirstOrDefaultAsync(cancellationToken);
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException(kind == NibrsReportSourceKind.Arrest ? "Arrest not found." : "Citation not found.");

        var arrestKind = NibrsReportSources.ToArrestKind(kind);
        var settings = await AgencyNibrsSettings.GetAsync(db, agencyId, cancellationToken);
        var set = await NibrsArresteeLoader.ForRecordAsync(db, jurisdictionId, arrestKind, id, settings, cancellationToken);
        var classified = set.Containing(arrestKind, id);
        var current = NibrsReportSources.AssessGroupB(classified, arrestKind, id, settings);

        // The detail can name another record of the apprehension ("reported under Citation CT-...") or say a linked
        // incident reports it as an arrestee, so it is given only to a caller who may open both (specification, "What
        // each view shows to whom"). A Group B report is the primary record's own data, which the caller can read.
        // Recording an acceptance confirms the report, which is the primary record's data, and its answer says whether
        // this record is the primary: only for a caller who may open every record of the apprehension.
        var opensApprehension = classified is null || NibrsArresteeViews.CanOpen(classified.Apprehension, reader);
        return new Source(agencyId, recordNumber, current,
            ReasonDetail: opensApprehension && reader.HasPermission(Permissions.IncidentRead),
            OpensEveryRecord: opensApprehension);
    }

    /// <summary>
    /// Refuses a source the caller may not read. A deleted source's report is exactly the one the state must be asked to
    /// delete, and that duty is <c>nibrs.report</c>'s, not the duty of whoever may restore the record (roadmap 1.3, D30,
    /// the ruling of 2026-11-29). So a deleted record is allowed exactly when the caller could read it were it not
    /// deleted: the agency, the source type's read permission and any record restriction still apply
    /// (<c>WhereReadableDeletedOrNot</c>). Nothing of the deleted record is read back.
    /// </summary>
    public static async Task EnsureSourceReadableOrDeletedAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, NibrsReportSourceKind kind, Guid id, CancellationToken cancellationToken)
    {
        var readable = kind switch
        {
            NibrsReportSourceKind.Incident => await db.Incidents.WhereReadableDeletedOrNot(access)
                .AnyAsync(i => i.Id == id && i.JurisdictionId == jurisdictionId, cancellationToken),
            NibrsReportSourceKind.Arrest => await db.Arrests.WhereReadableDeletedOrNot(access)
                .AnyAsync(a => a.Id == id && a.JurisdictionId == jurisdictionId, cancellationToken),
            _ => await db.Citations.WhereReadableDeletedOrNot(access)
                .AnyAsync(c => c.Id == id && c.JurisdictionId == jurisdictionId, cancellationToken),
        };
        if (!readable)
            throw new InvalidOperationException($"{kind} not found.");
    }
}

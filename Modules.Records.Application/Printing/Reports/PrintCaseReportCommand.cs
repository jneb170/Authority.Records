using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Prints a case report (1.7): the case summary and its status history, screening and solvability, the activity
/// log, tasks and prosecutor filings (number, status, decision; the packet has its own export). Read through the
/// queries the case page uses. Pass the case's own id (the API) or its incident's record number (the case page).
/// </summary>
[RequiresPermission(Permissions.RecordsPrint)]
[Audited(AuditKind.Print)]
public sealed record PrintCaseReportCommand(
    Guid? CaseId = null, long? IncidentRecordNumber = null, IReadOnlyList<string>? Sections = null, string? Recipient = null)
    : IRequest<RecordReport>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId ?? Guid.Empty), .. IncidentRecordNumber is { } number ? [RecordTarget.ByNumber(RecordAccess.CaseRecordType, number)] : Array.Empty<RecordTarget>()];

    /// <summary>The case printed, or the incident whose case it is (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        CaseId is { } id ? [AuditSubject.ById(AuditSubjects.Case, id)]
        : IncidentRecordNumber is { } number ? [AuditSubject.ByNumber(AuditSubjects.Incident, number)]
        : [];
}

public sealed class PrintCaseReportValidator : AbstractValidator<PrintCaseReportCommand>
{
    public PrintCaseReportValidator()
    {
        RuleFor(x => x).Must(x => (x.CaseId is not null) ^ (x.IncidentRecordNumber is not null))
            .WithMessage("Name the case by its id or its incident's record number, not both.");
        RuleForEach(x => x.Sections).Must(code => PrintSections.CaseReport.Contains(code, StringComparer.OrdinalIgnoreCase))
            .WithMessage(code => $"'{code}' is not a section of the case report. Use {string.Join(", ", PrintSections.CaseReport)}.");
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintCaseReportHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintCaseReportCommand, RecordReport>
{
    /// <summary>Named on the front page when the printer may read the case but not its incident (roadmap 1.8, D25).</summary>
    internal const string IncidentFilesNotIncluded = "The incident's attachments (not available)";

    public async Task<RecordReport> Handle(PrintCaseReportCommand request, CancellationToken cancellationToken)
    {
        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var body = await new CaseReportBuilder(sender, db, tenant, currentUser, p).BuildAsync(request, cancellationToken);
        return await p.FinishAsync(body, request.Recipient, cancellationToken);
    }
}

/// <summary>
/// The case report's own words, read as the case page reads them, before anything is logged.
/// </summary>
internal sealed class CaseReportBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    private static readonly IReadOnlyDictionary<string, string[]> Needs = new Dictionary<string, string[]>
    {
        // Roadmap 1.8, D25: the files' index, read through the list the case page reads, which needs records.read.
        [PrintSections.Attachments] = [Permissions.RecordsRead],
    };

    public async Task<RecordReportBody> BuildAsync(PrintCaseReportCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.CaseRead))
            throw new UnauthorizedAccessException("Printing a case needs permission to read cases.");

        // The case page reads a case by its incident; the API names the case itself. Either way through the cases the user
        // can see (roadmap 1.3) and their incidents' soft-delete filter: a deleted incident's case is not printable.
        var access = db.Access;
        if (!access.CanReadCases)
            throw new InvalidOperationException("Case record not found.");
        // The case decides, by its own Visibility filter (which covers it by the unit it is assigned to as well as by its
        // incident's: owner, 6 December 2026, 15:41 UTC); its incident is read to decide (past its own Visibility filter, which a
        // reader of the case may not pass), only to find the case by its number; a deleted incident's case is not printable.
        var cases = from c in db.Cases.AsNoTracking()
                    join i in db.Incidents.AsNoTracking().ReadToDecide(access) on c.IncidentId equals i.Id
                    where !i.IsDeleted
                    select new { c.Id, c.IncidentId, i.RecordNumber };
        var found = request.IncidentRecordNumber is { } byNumber
            ? await cases.Where(x => x.RecordNumber == byNumber).FirstOrDefaultAsync(cancellationToken)
            : await cases.Where(x => x.Id == request.CaseId).FirstOrDefaultAsync(cancellationToken);
        // Addressed by its incident's number, the case is not found by a reader who may not see the incident (one who sees the
        // case only through the unit it is assigned to): the request names the incident, as the case read by number does.
        if (found is null
            || (request.IncidentRecordNumber is not null && await CaseVisibility.IsIncidentHiddenAsync(db, found.IncidentId, cancellationToken)))
            throw new InvalidOperationException("Case record not found.");
        long? incidentRecordNumber = found.RecordNumber;

        var detail = await sender.Send(new GetCaseByIncidentQuery(incidentRecordNumber.Value) { AsRecorded = true }, cancellationToken)
            ?? throw new InvalidOperationException("Case record not found.");
        var s = detail.Summary;

        await p.LoadAsync(cancellationToken);
        var notIncluded = new List<string>();
        var sections = p.Sections(request.Sections, p.Settings.CaseSections, PrintSections.CaseReport, Needs, notIncluded);
        var number = string.IsNullOrWhiteSpace(s.IncidentNum) ? $"#{s.IncidentRecordNumber}" : s.IncidentNum;
        // Roadmap 1.19 PR 6 (D26): a victim's pseudonym in force on the case's incident replaces their name in the case's
        // free text and on its filings; read to decide.
        var pseudonyms = await p.PseudonymsAsync([s.IncidentId], cancellationToken);
        // Roadmap 1.27: a summary cut inside a victim's details is substituted from the whole description.
        var whole = await PrintPseudonyms.WholeDescriptionsAsync(db, [(s.IncidentId, s.IncidentSummary)], CaseReadModel.MaxSummaryLength, cancellationToken);

        // What the case says of a filing that this paper leaves out with its arrest, as a reader whom that arrest's seal closes it to is told (CaseDetailReader).
        var leftOut = await CaseFilingSeals.MomentsOfAsync(db, s.Id, p.LeavesOut.ToList(), cancellationToken);

        var built = new List<ReportSection>
        {
            new(PrintSections.Front, "Case", [
                new ReportFields([
                    new("Incident", number),
                    new("Summary", pseudonyms.Summary(s.IncidentSummary, whole.GetValueOrDefault(s.IncidentId), CaseReadModel.MaxSummaryLength)),
                    new("Status", CaseStatuses.Label(s.Status)),
                    new("Disposition", s.Disposition is null ? null : CaseDispositions.Label(s.Disposition)),
                    new("Disposition reason", pseudonyms.Text(detail.DispositionReason)),
                    new("Investigator", s.PrimaryInvestigatorName ?? "Unassigned"),
                    new("Unit", s.AssignedUnitName),
                    new("Opened", p.Time(s.OpenedAtUtc)),
                    new("Assigned", s.AssignedAtUtc is { } assigned ? p.Time(assigned) : null),
                    new("Closed", s.ClosedAtUtc is { } closed ? p.Time(closed) : null),
                    new("Top offense", s.TopOffense),
                ]),
                new ReportTable(["When", "What", "Detail", "By"],
                    // Oldest first: the query's newest-first order (with its tie-breaker for events at one instant), reversed.
                    Enumerable.Reverse(detail.History).Select(h => (IReadOnlyList<string?>)[
                        p.Time(h.OnUtc), pseudonyms.Text(h.Title), pseudonyms.Text(Join(h.Detail, leftOut.Contains((s.Id, h.OnUtc)) ? null : h.Reason)), h.ByName]).ToList(),
                    "No history."),
            ]),
        };

        if (sections.Contains(PrintSections.Screening))
        {
            var blocks = new List<ReportBlock>();
            if (detail.Screening is { } screening)
                blocks.Add(new ReportFields([
                    new("Screening decision", screening.Decision == CaseScreening.Declined ? "Screened out" : "Screened in"),
                    new("Reason", screening.DeclineReasonLabel),
                    new("Screened", $"{p.Time(screening.ScreenedAtUtc)}{(screening.ScreenedByName is null ? "" : ", " + screening.ScreenedByName)}"),
                ]));
            if (detail.Solvability?.Current is { } current)
                blocks.Add(new ReportFields([
                    new("Solvability score", $"{current.Score} of {detail.Solvability.MaxScore} (threshold {detail.Solvability.Threshold})"),
                    new("Factors", current.Factors.Count == 0 ? "None" : string.Join("; ", current.Factors.Select(SolvabilityFactors.Label))),
                    new("Assessed", $"{p.Time(current.AssessedOnUtc)}{(current.AssessedByName is null ? "" : ", " + current.AssessedByName)}"),
                ]));
            built.Add(new ReportSection(PrintSections.Screening, "Screening and solvability",
                blocks.Count > 0 ? blocks : [new ReportNote("Not screened.")]));
        }

        if (sections.Contains(PrintSections.Activities))
            built.Add(new ReportSection(PrintSections.Activities, "Activity log", [
                new ReportTable(["Performed", "Activity", "Summary", "By"],
                    Enumerable.Reverse(detail.Activities).Select(a => (IReadOnlyList<string?>)[
                        p.Time(a.PerformedOnUtc), a.TypeLabel + (a.IsStruck ? " (struck)" : ""), pseudonyms.Text(a.Summary), a.PerformedByName]).ToList(),
                    "No activity logged."),
            ]));

        if (sections.Contains(PrintSections.Tasks))
            built.Add(new ReportSection(PrintSections.Tasks, "Tasks", [
                new ReportTable(["Due", "Task", "Instructions", "Assigned to", "Status"],
                    // In the case page's order: open tasks by due date, then those done or cancelled.
                    detail.Tasks.Select(t => (IReadOnlyList<string?>)[
                        t.DueOn.ToString("MM/dd/yyyy", System.Globalization.CultureInfo.InvariantCulture), t.TypeLabel,
                        leftOut.Contains((s.Id, t.AssignedOnUtc)) ? t.TypeLabel : pseudonyms.Text(t.Instructions), t.AssigneeName, t.Status + (t.IsOverdue ? " (overdue)" : "")]).ToList(), "No tasks."),
            ]));

        var juvenile = false;
        if (sections.Contains(PrintSections.Filings))
        {
            // Each filing by the arrest it names, read to decide: the list gives no arrest for one the printer may not see.
            var arrestOf = await db.CaseFilings.AsNoTracking().WhereArrestOpenTo(db.Access).Where(f => f.CaseId == s.Id && f.ArrestId != null)
                .ToDictionaryAsync(f => f.Id, f => f.ArrestId!.Value, cancellationToken);
            var filings = p.Named((await sender.Send(new GetCaseFilingsQuery(s.Id) { AsRecorded = true }, cancellationToken))?.Filings ?? [],
                f => arrestOf.GetValueOrDefault(f.Id));
            // A filing keeps no copy of its defendant: they are asked about by their record, as the case page asks (CaseFilingPseudonyms.Shown).
            var defendants = pseudonyms.IsNothing ? pseudonyms
                : await p.PseudonymsAsync([s.IncidentId], cancellationToken, asking: filings.Select(f => (Guid?)f.DefendantNameId));
            // A defendant is marked by the exports' rule, at the incident's occurred date (else the case's opening) and when
            // what the arrest the filing names is for happened, or because that arrest is restricted as a juvenile's.
            var facts = new Export.LinkedRecordFacts(db);
            await facts.LoadAsync(filings.Select(f => (Guid?)f.DefendantNameId), [s.IncidentId], cancellationToken, arrestOf.Values);
            var conduct = facts.OccurredOn(s.IncidentId, p.Zone)
                ?? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.OpenedAtUtc, DateTimeKind.Utc), p.Zone).Date;
            bool IsJuvenile(Guid filingId, Guid nameId)
            {
                Guid? arrestId = arrestOf.TryGetValue(filingId, out var named) ? named : null;
                return (arrestId is { } of && facts.IsRestrictedAsJuvenile(of)) || Export.ExportContext.WasJuvenile([facts.BirthOf(nameId)],
                    [conduct, arrestId is { } arrest ? facts.ConductOfArrest(arrest, p.Zone) : null], p.AdultCriminalAge);
            }
            juvenile = filings.Any(f => IsJuvenile(f.Id, f.DefendantNameId));
            built.Add(new ReportSection(PrintSections.Filings, "Prosecutor filings", [
                new ReportTable(["Filing", "Defendant", "Office", "Status", "Filed", "Decision"],
                    filings.OrderBy(f => f.Number).Select(f => (IReadOnlyList<string?>)[
                        f.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        // A defendant name withheld from a reader who cannot read names is "Not shown", as other
                        // prints say of a withheld value; the juvenile marking stays (1.7's rule).
                        (defendants.VictimOf(f.DefendantNameId, f.DefendantName, facts.BirthOf(f.DefendantNameId))?.NameCell ?? f.DefendantName ?? "Not shown")
                            + (IsJuvenile(f.Id, f.DefendantNameId) ? " (JUVENILE)" : ""), f.ProsecutorOffice,
                        f.StatusLabel, f.FiledAtUtc is { } filed ? p.Time(filed) : null,
                        f.DecidedAtUtc is { } decided ? Join(p.Time(decided), f.DeclineReasonLabel) : null]).ToList(), "No filings."),
            ]));
        }

        var incidentFilesLeftOut = false;
        var attachedFiles = 0;
        var incidentFiles = 0;
        var filesWithheld = false;
        if (sections.Contains(PrintSections.Attachments))
        {
            // Roadmap 1.8, D25: the case's own files, then its incident's ("CASE-A1" and "INC-A1" apart), as indexes. The case's
            // assigned unit covers the case, not its incident (the owner's ruling of 7 December 2026): a reader who may not see
            // the incident gets the case's own files only, and the print names the incident's as left out.
            var agencyId = tenant.GetAgencyId();
            var files = (await AttachmentIndex.ReadAsync(sender, db, agencyId, AttachmentOwnerTypes.Case, s.Id, cancellationToken)).ToList();
            var ownFiles = files.Count;
            if (await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Incident, s.IncidentId, cancellationToken))
                files.AddRange(await AttachmentIndex.ReadAsync(sender, db, agencyId, AttachmentOwnerTypes.Incident, s.IncidentId, cancellationToken));
            else
            {
                incidentFilesLeftOut = true;
                notIncluded.Add(PrintCaseReportHandler.IncidentFilesNotIncluded);
            }
            built.Add(AttachmentPrintSection.Build(files, p, pseudonyms, caseFilesOnly: incidentFilesLeftOut));
            attachedFiles = files.Count;
            incidentFiles = files.Count - ownFiles;
            filesWithheld = files.Any(f => f.Withheld);
        }

        if (await p.PseudonymNoteAsync(pseudonyms, cancellationToken) is { } note)
            built[0] = built[0] with { Blocks = [note, .. built[0].Blocks] };
        // Logged as it was printed: without the incident's files the index held the case's only.
        var printed = built.Select(x => x.Code).Where(c => c != PrintSections.Front)
            .Select(c => c == PrintSections.Attachments && incidentFilesLeftOut ? PrintSections.Attachments + ":case" : c)
            .ToList();
        return new RecordReportBody(RecordOutputs.CaseReport, "Case", s.Id, s.IncidentRecordNumber, "Case report", $"Case on incident {number}",
            null, built, printed, notIncluded, juvenile, attachedFiles, FilesWithheld: filesWithheld, IncidentFiles: incidentFiles);
    }

    private static string? Join(string? a, string? b) =>
        string.IsNullOrWhiteSpace(a) ? b : string.IsNullOrWhiteSpace(b) ? a : $"{a}. {b}";
}

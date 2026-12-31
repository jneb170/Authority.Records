using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Charges.Queries.GetChargesByCitation;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Narratives;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The paper of a sealed record for a person who is not a criminal justice agency (roadmap 1.20 PR 7c-2; 3.3 D19, B12 (2)). It lists what it prints, so a field that a
/// later PR adds to a record's own report is not on it. What somebody typed comes from <see cref="CourtOrderPrivateCopy"/> as a custodian answered it, and people from
/// <see cref="CourtOrderPrivateCopyPeople"/>; anything else is a code, a day or time, a number of the record itself or a fixed label. Nothing is numbered or
/// counted, and a part with nothing in it is not on the paper: whether nothing was recorded or it was left off is not told.
/// </summary>
internal sealed class CourtOrderPrivateCopyPaper(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ReportPrinter p, CourtOrder order, CourtOrderPrivateCopy copy)
{
    /// <summary>On the first page of every such copy, whether or not anything was left out of it.</summary>
    internal const string NotShown =
        "This copy does not show what identifies any other juvenile, what the law keeps confidential, other records, photographs, attached files or the agency's "
        + "internal notes.";

    /// <summary>The record of a line, or a refusal while a text of it waits for an answer.</summary>
    public async Task<RecordReportBody> BuildAsync(CourtOrderScopeLine line, CancellationToken cancellationToken)
    {
        copy.RequireAnswered(line.Id);
        await p.LoadAsync(cancellationToken);
        return line.RecordType switch
        {
            CourtOrders.ArrestRecord => await ArrestAsync(line.RecordId, cancellationToken),
            CourtOrders.CitationRecord => await CitationAsync(line.RecordId, cancellationToken),
            CourtOrders.IncidentRecord => await IncidentAsync(line.RecordId, cancellationToken),
            CourtOrders.CaseRecord => await CaseAsync(line.RecordId, cancellationToken),
            _ => throw new Domain.Common.Exceptions.DomainException("court-order.record", "The order lists a record that is not printed for an inspection."),
        };
    }

    /// <summary>
    /// The first page: the order, whom the record was printed for and what the paper is. The same for every record but for the record's own name: it says nothing of
    /// what this one left out. The purpose is not on it, which was typed and can name somebody.
    /// </summary>
    public ReportSection Cover(RecordReportBody body)
    {
        var kind = CourtOrderKinds.FindAny(order.KindCode);
        return new ReportSection(PrintSections.Front, CourtOrderInspectionCopy.CoverTitle,
        [
            Fields(
                new("Agency's order number", order.DisplayNumber),
                new("Order", kind?.Label ?? order.KindCode),
                // Typed where the kind of order cites none.
                new("Authority", kind?.Authority ?? copy.Unread(order.Authority)),
                new("Court", order.Court),
                new("Cause number", order.CauseNumber),
                new("Printed for", order.InspectorName),
                new("Named in the order as", kind?.FindInspector(order.InspectorKind)?.Label),
                new("Last day of the inspection", order.InspectionEndsOn?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)),
                new("Released by the court to", order.InspectionReleasedTo),
                new("Record", body.RecordLabel)),
            CourtOrderInspectionCopy.SealedNote(order),
            new ReportNote(NotShown),
        ]);
    }

    // ---- Each kind of record ----

    private async Task<RecordReportBody> ArrestAsync(Guid id, CancellationToken cancellationToken)
    {
        var arrest = await sender.Send(new GetArrestByIdQuery(id), cancellationToken) ?? throw NotFound();
        var number = Number(arrest.ArrestNum, arrest.RecordNumber);
        var custody = await sender.Send(new GetArrestCustodyQuery(id) { AsRecorded = true }, cancellationToken);
        var label = await ReportParts.LabelsAsync(db, tenant, [custody?.ReleaseMethodId], cancellationToken);
        var charges = await sender.Send(new GetChargesByArrestQuery(id), cancellationToken);
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync([], [], cancellationToken, [id]);
        var isDated = charges.Any(c => c.ArrestLine?.OffenseDate is not null);

        string? Time(CustodyTimeDto? time) => time is null ? null : p.WallClock(time.At, time.Zone);
        ReportField Custody(string field, string? value) => new(ArrestCustodyFields.Label(field, custody?.Answer), value);
        return Body(CourtOrders.ArrestRecord, id, arrest.RecordNumber, "Arrest report", $"Arrest {number}",
            arrest.Status == nameof(RecordStatus.Draft) ? "DRAFT" : null,
            facts.IsRestrictedAsJuvenile(id)
                || copy.People.SubjectMayBeUnder(p.AdultCriminalAge, id, [arrest.ArrestedAt.Date, .. facts.ConductOfArrest(id, p.Zone) is { } conduct ? [conduct] : Array.Empty<DateTime?>()]),
        [
            new(PrintSections.Front, "Arrest",
            [
                Fields(
                    new("Arrest number", number),
                    new("Record", Text(arrest.RecordNumber)),
                    new("Status", arrest.Status),
                    new("Arrested", p.WallClock(arrest.ArrestedAt, arrest.ArrestedAtZone, arrest.ArrestedAtTimeUnknown)),
                    new("Location", copy.PrintedPlace(id)),
                    new("Arresting officer", Officer(arrest.Officers, OfficerOfRecordRoles.Arresting))),
                Person(),
                Fields(
                    Custody(ArrestCustodyFields.Answer, custody?.Answer is { } answer ? ArrestCustodyAnswers.Label(answer) : null),
                    Custody(ArrestCustodyFields.BookedAt, Time(custody?.BookedAt)),
                    Custody(ArrestCustodyFields.ReleasedAt, Time(custody?.ReleasedAt)),
                    Custody(ArrestCustodyFields.ReleaseMethod, label(custody?.ReleaseMethodId))),
            ]),
            new(PrintSections.Charges, "Charges",
            [
                new ReportTable(["Charge", "Statute", "Level", "Counts", .. isDated ? ["Offense date"] : Array.Empty<string>()], charges.Select(c => (IReadOnlyList<string?>)
                [
                    c.OffenseName, c.StatuteLabel, c.LevelLabel, Text(c.ArrestLine?.Counts ?? 1),
                    .. isDated ? [c.ArrestLine?.OffenseDate?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)] : Array.Empty<string?>(),
                ]).ToList()),
            ]),
            await NarrativesAsync(id, cancellationToken),
        ]);
    }

    private async Task<RecordReportBody> CitationAsync(Guid id, CancellationToken cancellationToken)
    {
        var citation = await sender.Send(new GetCitationByIdQuery(id) { AsRecorded = true }, cancellationToken) ?? throw NotFound();
        var number = Number(citation.CitationNum, citation.RecordNumber);
        var details = citation.OffenseDetails;
        // The row the review has the citation's two typed details by: its id is not on what a citation's page is given.
        var detailsId = await db.CitationOffenseDetails.AsNoTracking().Where(d => d.CitationId == id).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(cancellationToken);
        string? Typed(string field) => detailsId is { } row ? copy.Printed("CitationOffenseDetails", row, field) : null;
        var label = await ReportParts.LabelsAsync(
            db, tenant, [citation.CourtId, details?.ViolationSourceTypeId, details?.ViolationGroupId, details?.SpeedBandId], cancellationToken);
        var charges = await sender.Send(new GetChargesByCitationQuery(id), cancellationToken);
        return Body(CourtOrders.CitationRecord, id, citation.RecordNumber, "Citation", $"Citation {number}", CitationReportBuilder.WatermarkOf(citation),
            copy.People.SubjectMayBeUnder(p.AdultCriminalAge, id, [citation.IssueDate.Date]),
        [
            new(PrintSections.Front, "Citation",
            [
                Fields(
                    new("Citation number", number),
                    new("Record", Text(citation.RecordNumber)),
                    new("Status", citation.IsIssued ? "Issued" : "Pending"),
                    new("Issued", p.WallClock(citation.IssueDate, citation.IssuedAtZone, citation.IssuedAtTimeUnknown)),
                    new("Location", copy.PrintedPlace(id)),
                    new("Occurred at", Typed("OccurredAtText")),
                    new("Officer", copy.Unread(citation.OfficerProfile is { } o ? ReportParts.Joined(", ", o.OfficerName, o.Title, o.BadgeOrIdentifier) : null)),
                    new("Court", label(citation.CourtId))),
                Person(),
                Fields(
                    new("Violation source", label(details?.ViolationSourceTypeId)),
                    new("Section", copy.Unread(details?.ViolationSection)),
                    new("Violation group", label(details?.ViolationGroupId)),
                    new("Speed", details?.SpeedMph is { } speed ? $"{Text(speed)} mph" : null),
                    new("Zone", details?.ZoneMph is { } zone ? $"{Text(zone)} mph" : null),
                    new("Speed band", label(details?.SpeedBandId))),
                Words("Description", copy.Printed("Citations", id, "Description")),
                Words("Other violations", Typed("NarrativeOtherViolations")),
            ]),
            Charges(charges),
            await NarrativesAsync(id, cancellationToken),
        ]);
    }

    private async Task<RecordReportBody> IncidentAsync(Guid id, CancellationToken cancellationToken)
    {
        var incident = await sender.Send(new GetIncidentByIdQuery(id) { AsRecorded = true }, cancellationToken) ?? throw NotFound();
        var number = Number(incident.Details.IncidentNum, incident.RecordNumber);
        var charges = await sender.Send(new GetChargesByIncidentQuery(id), cancellationToken);
        var nibrs = await sender.Send(new GetIncidentNibrsQuery(id) { AsRecorded = true }, cancellationToken);
        return Body(CourtOrders.IncidentRecord, id, incident.RecordNumber, "Incident report", $"Incident {number}", IncidentReportBuilder.WatermarkOf(incident),
            copy.People.SubjectMayBeUnder(p.AdultCriminalAge, id, [OccurredOn(incident)]),
        [
            new(PrintSections.Front, "Incident",
            [
                Fields(
                    new("Incident number", number),
                    new("Record", Text(incident.RecordNumber)),
                    new("Status", incident.Status),
                    new("Occurred", incident.OccurredOn is null ? null : p.OccurredSpan(incident)),
                    new("Reported on", incident.ReportedOn is null ? null : p.ReportedOn(incident)),
                    new("Location", copy.PrintedPlace(id)),
                    new("Reporting officer", Officer(incident.Officers, OfficerOfRecordRoles.Reporting))),
                Words("Description", copy.Printed("Incidents", id, "Description")),
            ]),
            new(PrintSections.Persons, "Persons",
            [
                // By role and then by name, without the numbers their roles have on the report: a number that is missing would tell of somebody.
                new ReportTable(["Role", "Name"], copy.People.On(id).Select(x => (IReadOnlyList<string?>)[x.Role, x.Name]).ToList()),
            ]),
            new(PrintSections.Offenses, "Offenses and charges",
            [
                .. Charges(charges).Blocks,
                new ReportTable(["NIBRS offense", "Code", "Attempted or completed"], nibrs.Offenses
                    .Select(o => (IReadOnlyList<string?>)[o.OffenseName, o.OffenseCode, NibrsCodes.AttemptedCompleted.MeaningOf(o.Details.AttemptedCompleted)]).ToList()),
            ]),
            await NarrativesAsync(id, cancellationToken),
        ]);
    }

    private async Task<RecordReportBody> CaseAsync(Guid id, CancellationToken cancellationToken)
    {
        var own = await db.Cases.AsNoTracking().Where(c => c.AgencyId == db.Access.AgencyId && c.Id == id)
            .Select(c => new { c.IncidentId, c.Status, c.Disposition, c.OpenedAtUtc, c.ClosedAtUtc }).FirstOrDefaultAsync(cancellationToken) ?? throw NotFound();
        var report = await sender.Send(new GetIncidentByIdQuery(own.IncidentId) { AsRecorded = true }, cancellationToken) ?? throw NotFound();
        // A case has no number but its report's, and names it as its own report does.
        var number = Number(report.Details.IncidentNum, report.RecordNumber);

        // What was filed against the person, unless it names an arrest that is not on the order: by the arrest the filing holds, since a list leaves out one that
        // its reader cannot open. A filing that was only prepared is the agency's own work.
        var arrests = CourtOrderPrivateCopyPeople.LinesOf(order).Where(l => l.RecordType == CourtOrders.ArrestRecord).Select(l => l.RecordId).ToList();
        var filings = (await db.CaseFilings.AsNoTracking()
                .Where(f => f.CaseId == id && f.FiledAtUtc != null && f.DiscardedAtUtc == null && (f.ArrestId == null || arrests.Contains(f.ArrestId.Value)))
                .OrderBy(f => f.FiledAtUtc).ThenBy(f => f.Id)
                .Select(f => new { f.DefendantNameId, f.ArrestId, f.ProsecutorOfficeId, f.Status, f.FiledAtUtc, f.DecidedAtUtc, f.DeclineReason }).ToListAsync(cancellationToken))
            .Where(f => copy.People.StandingOf(f.DefendantNameId) == PrivateCopyStanding.Subject).ToList();
        var label = await ReportParts.LabelsAsync(db, tenant, filings.Select(f => (Guid?)f.ProsecutorOfficeId), cancellationToken);
        var facts = new LinkedRecordFacts(db);
        var filed = filings.Select(f => f.ArrestId).OfType<Guid>().ToList();
        await facts.LoadAsync([], [], cancellationToken, filed);
        var opened = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(own.OpenedAtUtc, DateTimeKind.Utc), p.Zone).Date;

        return Body(CourtOrders.CaseRecord, id, report.RecordNumber, "Case report", $"Case on incident {number}", null,
            filed.Any(facts.IsRestrictedAsJuvenile) || copy.People.SubjectMayBeUnder(p.AdultCriminalAge, own.IncidentId, [OccurredOn(report) ?? opened]),
        [
            new(PrintSections.Front, "Case",
            [
                Fields(
                    new("Incident", number),
                    new("Status", CaseStatuses.Label(own.Status)),
                    new("Disposition", own.Disposition is null ? null : CaseDispositions.Label(own.Disposition)),
                    new("Opened", p.Time(own.OpenedAtUtc)),
                    new("Closed", own.ClosedAtUtc is { } closed ? p.Time(closed) : null)),
                Words("Summary", copy.Printed("Incidents", own.IncidentId, "Description")),
                Words("Disposition reason", copy.Printed("Cases", id, "DispositionReason")),
            ]),
            new(PrintSections.Filings, "Prosecutor filings",
            [
                new ReportTable(["Office", "Status", "Filed", "Decision"], filings.Select(f => (IReadOnlyList<string?>)
                [
                    label(f.ProsecutorOfficeId), CaseFilings.StatusLabel(f.Status), p.Time(f.FiledAtUtc!.Value),
                    ReportParts.Joined(". ", f.DecidedAtUtc is { } decided ? p.Time(decided) : null, f.DeclineReason is { } reason ? CaseFilings.DeclineReasonLabel(reason) : null),
                ]).ToList()),
            ]),
        ]);
    }

    // ---- What they share ----

    /// <summary>
    /// The narratives and supplements of a record in its own order: what each is, its title and its text, and of a supplement that nobody approved that it is not. One
    /// whose text is left off is not there at all, because a title alone would say so. Who wrote it and when are not on the copy.
    /// </summary>
    private async Task<ReportSection> NarrativesAsync(Guid recordId, CancellationToken cancellationToken)
    {
        var narratives = (await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerId == recordId
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                select new { narrative.Id, narrative.KindId, link.IsSupplement, link.ReviewStatus, link.DisplayOrder, link.LinkedAtUtc }).ToListAsync(cancellationToken))
            .OrderBy(n => n.DisplayOrder).ThenBy(n => n.LinkedAtUtc).ThenBy(n => n.Id).ToList();
        var kinds = await NarrativeKindChoice.LabelsAsync(db, narratives.Select(n => n.KindId), cancellationToken);
        var blocks = new List<ReportBlock>();
        foreach (var n in narratives)
            if (copy.Printed("Narratives", n.Id, "Content") is { } text)
                blocks.Add(new ReportText(
                    ReportParts.Joined(": ", NarrativeKindChoice.Heading(n.IsSupplement, n.KindId is { } kind ? kinds.GetValueOrDefault(kind) : null),
                        copy.Printed("Narratives", n.Id, "Title"))!,
                    n.IsSupplement && n.ReviewStatus is ReviewStatuses.Pending or ReviewStatuses.Returned or ReviewStatuses.NotSubmitted ? "Not approved" : null, text));
        return new ReportSection(PrintSections.Narratives, "Narratives", blocks);
    }

    /// <summary>
    /// Whom the record is about, as their name record has them now and as the custodian picked them. Not the copy the record made of its person: when a record was moved
    /// to somebody else, that copy is still of whoever it was made of.
    /// </summary>
    private ReportBlock Person() => Fields(new("Person", copy.People.SubjectName), new("Date of birth", ReportPrinter.Date(copy.People.SubjectBirth)));

    private static ReportSection Charges(IReadOnlyList<RecordChargeDto> charges) => new(PrintSections.Charges, "Charges",
        [new ReportTable(["Charge", "Statute", "Level"], charges.Select(c => (IReadOnlyList<string?>)[c.OffenseName, c.StatuteLabel, c.LevelLabel]).ToList())]);

    /// <summary>
    /// The user of the agency who answers for the record: their name and badge as they were when they were named on it. Looked through as what is typed is: the name of
    /// an account can be an e-mail address, and the officer can be somebody whose name the law withholds on one of the records.
    /// </summary>
    private string? Officer(IEnumerable<OfficerOfRecordDto> officers, string role) =>
        officers.FirstOrDefault(o => o.Role == role) is { } officer ? copy.Unread(OfficerOfRecord.Describe(officer.Name, officer.BadgeNumber, otherAgency: null)) : null;

    private DateTime? OccurredOn(IncidentDto incident) =>
        incident.OccurredOn is { } on ? p.LocalDate(on, incident.OccurredOnOffsetMinutes, incident.OccurredOnTimeZoneId) : null;

    /// <summary>Those with a value: a line without one would ask what is missing.</summary>
    private static ReportFields Fields(params ReportField[] fields) => new([.. fields.Where(f => !string.IsNullOrWhiteSpace(f.Value))]);

    /// <summary>A text somebody typed, or nothing.</summary>
    private static ReportBlock Words(string heading, string? text) => text is null ? Fields() : new ReportText(heading, null, text);

    private static bool SaysSomething(ReportBlock block) =>
        block switch { ReportFields fields => fields.Fields.Count > 0, ReportTable table => table.Rows.Count > 0, _ => true };

    /// <summary>The body without its empty parts. It lists no files and names nothing as left out: the first page says the same of every such copy.</summary>
    private static RecordReportBody Body(
        string recordType, Guid id, long recordNumber, string title, string label, string? watermark, bool isJuvenile, IReadOnlyList<ReportSection> sections)
    {
        var shown = sections.Select(s => s with { Blocks = s.Blocks.Where(SaysSomething).ToList() }).Where(s => s.Blocks.Count > 0).ToList();
        return new RecordReportBody(null, recordType, id, recordNumber, title, label, watermark, shown, [], [], isJuvenile);
    }

    private static string Number(string? number, long recordNumber) => string.IsNullOrWhiteSpace(number) ? $"#{Text(recordNumber)}" : number;

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static InvalidOperationException NotFound() => new("The record was not found.");
}

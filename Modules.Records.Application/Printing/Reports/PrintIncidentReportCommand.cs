using Modules.Records.Application.Incidents;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Charges.Queries.GetChargesByIncident;
using Modules.Records.Application.Citations.Queries.GetCitationsByIncident;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Prints an incident report for court, the prosecutor or the file (1.7): front page, persons, offenses and
/// charges, property, narratives, linked arrests and citations, and the case. Each section is read through the query the
/// incident page uses, so its permission and visibility apply; a section the viewer may not see is left out and
/// named on the front page. The print is recorded in the output log before it is returned. Pass the incident's id
/// (the API) or its record number (the pages).
/// </summary>
/// <param name="Sections">Section codes to print (<see cref="PrintSections.Incident"/>); null for the agency's defaults.</param>
/// <param name="Recipient">Who the copy is for, printed on the front page and logged, e.g. "Harris County DA".</param>
[RequiresPermission(Permissions.RecordsPrint)]
[Audited(AuditKind.Print)]
public sealed record PrintIncidentReportCommand(
    Guid? Id = null, long? RecordNumber = null, IReadOnlyList<string>? Sections = null, string? Recipient = null)
    : IRequest<RecordReport>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(Id ?? Guid.Empty), .. RecordNumber is { } number ? [RecordTarget.ByNumber(InvolvementOwnerTypes.Incident, number)] : Array.Empty<RecordTarget>()];

    /// <summary>The incident printed, by whichever key the caller gave (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Id is { } id ? [AuditSubject.ById(AuditSubjects.Incident, id)]
        : RecordNumber is { } number ? [AuditSubject.ByNumber(AuditSubjects.Incident, number)]
        : [];
}

public sealed class PrintIncidentReportValidator : AbstractValidator<PrintIncidentReportCommand>
{
    public PrintIncidentReportValidator()
    {
        RuleFor(x => x).Must(x => (x.Id is not null) ^ (x.RecordNumber is not null))
            .WithMessage("Name the incident by its id or its record number, not both.");
        RuleForEach(x => x.Sections).Must(code => PrintSections.Incident.Contains(code, StringComparer.OrdinalIgnoreCase))
            .WithMessage(code => $"'{code}' is not a section of the incident report. Use {string.Join(", ", PrintSections.Incident)}.");
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintIncidentReportHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintIncidentReportCommand, RecordReport>
{
    public async Task<RecordReport> Handle(PrintIncidentReportCommand request, CancellationToken cancellationToken)
    {
        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var body = await new IncidentReportBuilder(sender, db, tenant, currentUser, p).BuildAsync(request, cancellationToken);
        return await p.FinishAsync(body, request.Recipient, cancellationToken);
    }
}

/// <summary>
/// The incident report's own words, read as the incident page reads them, before anything is logged.
/// </summary>
internal sealed class IncidentReportBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    private static readonly IReadOnlyDictionary<string, string[]> Needs = new Dictionary<string, string[]>
    {
        [PrintSections.Persons] = [Permissions.RecordsRead],
        [PrintSections.Property] = [Permissions.PropertyRead],
        [PrintSections.Narratives] = [Permissions.RecordsRead],
        // Roadmap 1.8, D25: the files' index, read through the list the incident page reads, which needs records.read.
        [PrintSections.Attachments] = [Permissions.RecordsRead],
        [PrintSections.Case] = [Permissions.CaseRead],
    };

    /// <param name="withEvidence">Whether the property section says which items are in evidence: a court's return package says that it leaves custody out.</param>
    public async Task<RecordReportBody> BuildAsync(PrintIncidentReportCommand request, CancellationToken cancellationToken, bool withEvidence = true)
    {
        if (!currentUser.HasPermission(Permissions.IncidentRead))
            throw new UnauthorizedAccessException("Printing an incident needs permission to read incidents.");

        var incident = request.Id is { } id
            ? await sender.Send(new GetIncidentByIdQuery(id) { AsRecorded = true }, cancellationToken)
            : await sender.Send(new GetIncidentByRecordNumberQuery(request.RecordNumber!.Value) { AsRecorded = true }, cancellationToken);
        // The read model keeps deleted incidents (only holders of incident.delete list them); a deleted record is not printable.
        if (incident is null || incident.IsDeleted)
            throw new InvalidOperationException("Incident record not found.");

        await p.LoadAsync(cancellationToken);
        var notIncluded = new List<string>();
        var sections = p.Sections(request.Sections, p.Settings.IncidentSections, PrintSections.Incident, Needs, notIncluded);
        // Roadmap 1.19 PR 6 (D26): a victim's pseudonym in force replaces their name wherever this print ties them to the
        // incident, in every role, and in the free text; read to decide, whatever the printer can read.
        var pseudonyms = await p.PseudonymsAsync([incident.Id], cancellationToken);

        var built = new List<ReportSection>();
        var printed = new List<string>();
        var juvenile = false;
        var attachedFiles = 0;
        var filesWithheld = false;
        IReadOnlyList<AuditSubject> evidenceNamed = [];
        // The conduct date for the juvenile rule: the incident's occurred date in its own zone.
        DateTime? occurredDate = incident.OccurredOn is { } occurredUtc
            ? p.LocalDate(occurredUtc, incident.OccurredOnOffsetMinutes, incident.OccurredOnTimeZoneId)
            : null;
        var number = string.IsNullOrWhiteSpace(incident.Details.IncidentNum) ? $"#{incident.RecordNumber}" : incident.Details.IncidentNum;

        // Front page
        // A victim's home, where the incident happened there, is withheld with the rest of their address (D26).
        var location = await p.PlaceCellAsync(sender, incident.LocationId, pseudonyms, cancellationToken);
        // Post-MVP item 1 (the Records Administrator review's L2): who answers for the report, who approved it, and whether it
        // is cleared. Read past the printer's own reach only for what the report itself says.
        var standing = await db.Incidents.AsNoTracking().Where(i => i.Id == incident.Id)
            .Select(i => new
            {
                i.ApprovedAtUtc, i.ApprovedByUserId, i.ExceptionalClearance, i.ExceptionalClearanceDate,
                // Incident.ChangedAfterApproval: a change saved in an amendment since the last approval, which leaves the
                // report Approved where the agency audits amendments rather than asking for re-approval.
                ChangedAfterApproval = i.ApprovedAtUtc != null
                    && i.Amendments.Any(a => a.FirstChangedAtUtc != null && a.FirstChangedAtUtc >= i.ApprovedAtUtc),
            })
            .FirstOrDefaultAsync(cancellationToken);
        var names = await p.NamesAsync(
            standing?.ApprovedByUserId is { } approver ? [incident.CreatedBy, approver] : [incident.CreatedBy], cancellationToken);
        // A draft the interface engine started (roadmap 1G.0, D17) was entered by nobody.
        var startedFromCall = incident.CreatedBy == Guid.Empty && await db.InterfaceRecordSources.AsNoTracking()
            .AnyAsync(s => s.RecordId == incident.Id && s.MadeRecord && s.DraftedForUserId != null, cancellationToken);
        var reportingOfficer = incident.Officers.FirstOrDefault(o => o.Role == OfficerOfRecordRoles.Reporting);
        var assisting = incident.Officers.Where(o => o.Role == OfficerOfRecordRoles.Assisting)
            .Select(o => OfficerOfRecord.Describe(o.Name, o.BadgeNumber, o.OtherAgency)).ToList();
        // An approval names the version it approved: once the report has changed since (amended, whether or not that asks
        // for re-approval, reopened, returned or waiting on another review), the print says it was the last approval, never
        // that this copy is approved.
        ReportField? approval = incident.ReviewStatus == ReviewStatuses.NotRequired || standing?.ApprovedAtUtc is not { } approvedAt
            ? null
            : incident.ReviewStatus == ReviewStatuses.Approved && !standing.ChangedAfterApproval
                ? new ReportField("Approved by", $"{names.GetValueOrDefault(standing.ApprovedByUserId ?? Guid.Empty, "Unknown")}, {p.Time(approvedAt)}")
                : new ReportField("Last approved by",
                    $"{names.GetValueOrDefault(standing.ApprovedByUserId ?? Guid.Empty, "Unknown")}, {p.Time(approvedAt)} (changed since)");
        var clearance = await ClearanceAsync(incident.Id, standing?.ExceptionalClearance, standing?.ExceptionalClearanceDate, p, cancellationToken);
        built.Add(new ReportSection(PrintSections.Front, "Incident", [
            new ReportFields([
                new("Incident number", number),
                new("Record", incident.RecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("Status", incident.Status),
                // Roadmap 1.1: where the report stands in supervisor review, so an unapproved copy never reads as final.
                new("Supervisor review", ReviewStatuses.Label(incident.ReviewStatus)),
                // Post-MVP item 2: the span when an end was entered, and when the agency was told.
                new("Occurred", p.OccurredSpan(incident)),
                new("Reported on", p.ReportedOn(incident)),
                new("Location", location ?? (incident.LocationId is null ? "Not recorded" : "Not shown")),
                new("Reporting officer", reportingOfficer is null
                    ? "Not named" : OfficerOfRecord.Describe(reportingOfficer.Name, reportingOfficer.BadgeNumber, reportingOfficer.OtherAgency)),
                .. assisting.Count > 0 ? [new ReportField("Assisting officers", string.Join("; ", assisting))] : Array.Empty<ReportField>(),
                .. approval is not null ? [approval] : Array.Empty<ReportField>(),
                new("Clearance", clearance),
                new("Entered by", startedFromCall ? "Started automatically from a dispatch call" : names.GetValueOrDefault(incident.CreatedBy, "Unknown")),
                new("Report created", p.Time(incident.CreatedAtUtc)),
                new("CFS number", incident.Details.CFSNum),
                new("Local number", incident.Details.LocalNum),
                .. incident.VoidReason is { } reason ? [new ReportField("Voided", pseudonyms.Text(reason))] : Array.Empty<ReportField>(),
            ]),
            new ReportText("Description", null, string.IsNullOrWhiteSpace(incident.Details.Description) ? "None entered." : pseudonyms.Text(incident.Details.Description)!),
        ]));

        if (sections.Contains(PrintSections.Persons))
        {
            var persons = await sender.Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incident.Id) { AsRecorded = true }, cancellationToken);
            // Somebody protected on another report can live there too, and the copy begins with the name of the place (roadmap 1.12).
            var address = await p.CopiedAddressesAsync(persons.People.Select(x => ((Guid?)x.NameId, x.Snapshot?.Address)), cancellationToken);
            // In the query's order (by role, then number within the role), as the incident page lists them.
            var rows = persons.People.Select(x =>
            {
                var isJuvenile = p.IsJuvenile(x.AgeAtTime, x.EstimatedAgeLow, x.EstimatedAgeHigh);
                juvenile |= isJuvenile;
                var s = x.Snapshot;
                if (pseudonyms.NameCell(x.NameId, s?.DisplayName, s?.DateOfBirth) is { } pseudonym)
                    return (IReadOnlyList<string?>)[
                        $"{x.RoleLabel ?? "Person"} {x.SequenceNumber}",
                        pseudonym + (isJuvenile ? " (JUVENILE)" : ""),
                        PseudonymSubstitution.WithheldCell, AgeText(x), s?.Sex, s?.Race, PseudonymSubstitution.WithheldCell,
                        PseudonymSubstitution.WithheldCell];
                return (IReadOnlyList<string?>)[
                    $"{x.RoleLabel ?? "Person"} {x.SequenceNumber}",
                    // No record number for a printer who cannot read names (1.25 slice F), as the page shows it, nor
                    // for a deleted name record the printer may not see (roadmap 1.3, D30).
                    (s?.DisplayName ?? (x.NameRecordNumber is { } number ? $"Name No. {number}" : x.NameRecordDeleted ? "Deleted name record" : "Person"))
                        + (isJuvenile ? " (JUVENILE)" : ""),
                    ReportPrinter.Date(s?.DateOfBirth), AgeText(x), s?.Sex, s?.Race,
                    // A household member's address or phone that is the victim's is withheld too.
                    address(x.NameId, s?.Address, pseudonyms.AddressCell(null, s?.Address)),
                    s?.Phone is null ? null
                        : pseudonyms.IsVictimPhone(s.Phone) ? PseudonymSubstitution.WithheldCell
                        : s.Phone + (s.PhoneExtension is null ? "" : " x" + s.PhoneExtension)];
            }).ToList();
            List<ReportBlock> blocks = [
                new ReportTable(["Role", "Name", "Date of birth", "Age", "Sex", "Race", "Address", "Phone"], rows, "No persons on this report."),
            ];
            var arrestees = p.Named(persons.Arrestees, a => a.RecordId);
            if (arrestees.Count > 0)
            {
                // The exports' rule, with every date known for the person: the record's copy and the linked name's
                // date of birth, at the arrest or issue, this incident, and an arrest's own primary incident.
                var arresteeFacts = new Export.LinkedRecordFacts(db);
                await arresteeFacts.LoadAsync(arrestees.Select(a => a.NameId), [], cancellationToken,
                    arrestees.Where(a => a.RecordType == "Arrest").Select(a => a.RecordId));
                blocks.Add(new ReportNote("From the linked arrests and citations:"));
                blocks.Add(new ReportTable(["Role", "Name", "Date of birth", "Age", "Sex", "Race", "Record"],
                    arrestees.Select(a =>
                    {
                        var isJuvenile = p.IsJuvenile(a.AgeAtTime, null, null) || arresteeFacts.IsRestrictedAsJuvenile(a.RecordId)
                            || Export.ExportContext.WasJuvenile(
                                [a.DateOfBirth, arresteeFacts.BirthOf(a.NameId)],
                                [a.Date.Date, occurredDate, arresteeFacts.ConductOfArrest(a.RecordId, p.Zone)], p.AdultCriminalAge);
                        juvenile |= isJuvenile;
                        var pseudonym = pseudonyms.NameCell(a.NameId, a.DisplayName, a.DateOfBirth);
                        return (IReadOnlyList<string?>)[
                            a.RecordType == "Citation" ? "Cited (reported to NIBRS as an arrestee)" : "Arrestee",
                            (pseudonym ?? a.DisplayName) + (isJuvenile ? " (JUVENILE)" : ""),
                            pseudonym is null ? ReportPrinter.Date(a.DateOfBirth) : PseudonymSubstitution.WithheldCell,
                            a.AgeAtTime?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            a.Sex, a.Race, $"{a.RecordType} {OrHash(a.RecordNum, a.RecordNumber)}, {ReportPrinter.Date(a.Date)}"];
                    }).ToList()));
            }
            built.Add(new ReportSection(PrintSections.Persons, "Persons", blocks));
            printed.Add(PrintSections.Persons);
        }

        if (sections.Contains(PrintSections.Offenses))
        {
            var blocks = new List<ReportBlock>();
            if (p.Can(Permissions.ChargeRead))
            {
                var charges = await sender.Send(new GetChargesByIncidentQuery(incident.Id), cancellationToken);
                var dps = p.State.HasDpsOffenseCodeList;
                IReadOnlyList<string> headers = dps ? ["Charge", "Statute", "Level", "DPS code"] : ["Charge", "Statute", "Level"];
                blocks.Add(new ReportTable(headers, charges.Select(c => (IReadOnlyList<string?>)(dps
                    ? [c.OffenseName, c.StatuteLabel, c.LevelLabel, string.IsNullOrWhiteSpace(c.DpsOffenseCode) ? ReportPrinter.NoCode : c.DpsOffenseCode]
                    : [c.OffenseName, c.StatuteLabel, c.LevelLabel])).ToList(), "No charges linked."));
            }
            else
                notIncluded.Add("Charges (no permission)");

            var nibrs = await sender.Send(new GetIncidentNibrsQuery(incident.Id) { AsRecorded = true }, cancellationToken);
            blocks.Add(new ReportTable(["NIBRS offense", "Code", "Attempted or completed"],
                nibrs.Offenses.Select(o => (IReadOnlyList<string?>)[o.OffenseName, o.OffenseCode,
                    NibrsCodes.AttemptedCompleted.MeaningOf(o.Details.AttemptedCompleted)]).ToList(), "No NIBRS offenses entered."));
            built.Add(new ReportSection(PrintSections.Offenses, "Offenses and charges", blocks));
            // Logged as it was printed: without charges it held the NIBRS offenses only.
            printed.Add(p.Can(Permissions.ChargeRead) ? PrintSections.Offenses : PrintSections.Offenses + ":nibrs");
        }

        // Post-MVP item 7: on a report nobody has answered for, only where it shows signs of family violence, so other reports stay as they were.
        if (sections.Contains(PrintSections.FamilyViolence)
            && await sender.Send(new GetFamilyViolenceQuery(incident.Id), cancellationToken) is { } familyViolence
            && FamilyViolenceLines.Of(familyViolence, (at, zone) => p.WallClock(at, zone)) is { Count: > 0 } familyViolenceBlocks)
        {
            built.Add(new ReportSection(PrintSections.FamilyViolence, PrintSections.Label(PrintSections.FamilyViolence), familyViolenceBlocks));
            printed.Add(PrintSections.FamilyViolence);
        }

        if (sections.Contains(PrintSections.Property))
        {
            // The query the incident page's property section reads, so its rules apply here too: the report's own copy
            // of each item, a vehicle's identifiers only to a reader of vehicles (1.9 D24), unlinked entries left out.
            // Null means the report's property is not visible to the printer: named as left out, never printed as "none".
            var property = await sender.Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident.Id) { AsRecorded = true }, cancellationToken);
            if (property is null)
                notIncluded.Add($"{PrintSections.Label(PrintSections.Property)} (not available)");
            else
            {
                // A vehicle that leads back to a victim here is printed without its numbers (the owner's ruling of 23 December 2026).
                var vehicleOf = pseudonyms.IsNothing ? new Dictionary<Guid, Guid?>()
                    : await VictimVehicles.OfPropertyAsync(db, property.Select(x => x.PropertyItemId).OfType<Guid>().Distinct().ToList(), cancellationToken);
                bool OfVictim(ReportPropertyDto x) =>
                    pseudonyms.IsVictimVehicle(x.PropertyItemId is { } id ? vehicleOf.GetValueOrDefault(id) : null, vin: x.SerialNumberAsMarked);
                // By item number then role, as the incident page lists them; an item stolen then recovered is two rows.
                var evidence = withEvidence && property.Count > 0 ? await EvidenceAsync(incident.Id, cancellationToken) : Array.Empty<EvidenceItemListItemDto>().ToLookup(e => 0);
                evidenceNamed = property.Select(x => x.ItemNumber).Distinct().SelectMany(n => evidence[n]).Select(e => e.GetAuditSubject()).ToList();
                var inEvidence = evidenceNamed.Count > 0;
                built.Add(new ReportSection(PrintSections.Property, "Property", [
                    new ReportTable(["Item", "Description", "Role", "Serial number", "Quantity", "Value", .. inEvidence ? ["Evidence"] : Array.Empty<string>()],
                        property.Select(x => (IReadOnlyList<string?>)[
                            $"{x.ItemNumber}. {ItemTitle(x)}",
                            pseudonyms.Text(Joined(x.Color, x.Description)),
                            (string.IsNullOrWhiteSpace(x.RoleLabel) ? "Role not recorded" : x.RoleLabel)
                                + (x.InvolvedOn is { } on ? $", {ReportPrinter.Date(on)}" : ""),
                            OfVictim(x) ? PseudonymSubstitution.WithheldCell : SerialText(x),
                            x.Quantity?.ToString("N0", System.Globalization.CultureInfo.InvariantCulture),
                            ValueText(x),
                            .. inEvidence ? [string.Join("\n", evidence[x.ItemNumber].Select(EvidenceCell))]
                                : Array.Empty<string?>()]).ToList(),
                        "No property on this report."),
                    // Said whenever the column is there: an item with no tag beside it may be in evidence and out of the printing person's sight.
                    .. inEvidence ? [new ReportNote(EvidenceNote)] : Array.Empty<ReportBlock>(),
                ]));
                printed.Add(PrintSections.Property);
            }
        }

        if (sections.Contains(PrintSections.Narratives))
        {
            var narratives = await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id) { AsRecorded = true }, cancellationToken);
            // Post-MVP item 3, PR 2: a supplement may be written by anyone the agency's SupplementWriting admits, on an
            // approved or closed report, so each says who wrote it, when, and where it stands in its own review: the
            // report's approval on the front page never covers a supplement.
            var approvals = await SupplementApprovalsAsync(incident.Id, narratives, cancellationToken);
            var authors = await p.NamesAsync(
                narratives.Select(n => n.CreatedBy).Concat(approvals.Values.Select(a => a.By)), cancellationToken);
            // In the narratives' display order, as on the incident page.
            var blocks = narratives.Select(n => (ReportBlock)new ReportText(
                $"{Narratives.NarrativeKindChoice.Heading(n.IsSupplement, n.Kind)}: {pseudonyms.Text(n.Title)}",
                n.IsSupplement
                    ? $"Written by {authors.GetValueOrDefault(n.CreatedBy, "Unknown")}, {p.Time(n.CreatedAtUtc)}"
                      + SupplementStanding(n.SupplementReviewStatus, approvals.TryGetValue(n.Id, out var approval)
                          ? $"{authors.GetValueOrDefault(approval.By, "Unknown")}, {p.Time(approval.At)}" : null)
                    : $"{authors.GetValueOrDefault(n.CreatedBy, "Unknown")}, {p.Time(n.CreatedAtUtc)}",
                pseudonyms.Text(n.Content)!)).ToList();
            built.Add(new ReportSection(PrintSections.Narratives, "Narratives", blocks.Count > 0 ? blocks : [new ReportNote("No narratives.")]));
            printed.Add(PrintSections.Narratives);
        }

        if (sections.Contains(PrintSections.Attachments))
        {
            // Roadmap 1.8, D25: the incident's own files as an index, each withheld from a printer the pseudonym rule withholds
            // it from (D12), removed ones left out; never a file itself.
            var files = await AttachmentIndex.ReadAsync(sender, db, tenant.GetAgencyId(), AttachmentOwnerTypes.Incident, incident.Id, cancellationToken);
            built.Add(AttachmentPrintSection.Build(files, p, pseudonyms));
            attachedFiles = files.Count;
            filesWithheld = files.Any(f => f.Withheld);
            printed.Add(PrintSections.Attachments);
        }

        if (sections.Contains(PrintSections.Links))
        {
            var blocks = new List<ReportBlock>();
            if (p.Can(Permissions.ArrestRead))
            {
                var arrests = p.Named(await sender.Send(new GetArrestsByIncidentQuery(incident.Id) { AsRecorded = true }, cancellationToken), a => a.Id);
                var facts = new Export.LinkedRecordFacts(db);
                await facts.LoadAsync(arrests.Select(a => a.NameId), [], cancellationToken, arrests.Select(a => a.Id));
                blocks.Add(new ReportTable(["Arrest", "Person", "Arrested", "Status"],
                    arrests.Select(a =>
                    {
                        // The exports' rule: either known date of birth, at the arrest, this incident or the arrest's
                        // own primary incident (which may be another, earlier one); or restricted as a juvenile's.
                        var isJuvenile = facts.IsRestrictedAsJuvenile(a.Id) || Export.ExportContext.WasJuvenile(
                            [a.AtTimeOfName?.DateOfBirth, facts.BirthOf(a.NameId)],
                            [a.ArrestedAt.Date, occurredDate, facts.ConductOfArrest(a.Id, p.Zone)], p.AdultCriminalAge);
                        juvenile |= isJuvenile;
                        return (IReadOnlyList<string?>)[OrHash(a.ArrestNum, a.RecordNumber),
                            (pseudonyms.NameCell(a.NameId, ReportPrinter.PersonName(a.AtTimeOfName, a.SuspectName), a.AtTimeOfName?.DateOfBirth ?? facts.BirthOf(a.NameId))
                                ?? ReportPrinter.PersonName(a.AtTimeOfName, a.SuspectName)) + (isJuvenile ? " (JUVENILE)" : ""),
                            p.WallClock(a.ArrestedAt, a.ArrestedAtZone, a.ArrestedAtTimeUnknown), a.Status];
                    }).ToList(), "No arrests linked."));
            }
            else
                notIncluded.Add(ArrestsNotIncluded);

            if (p.Can(Permissions.CitationRead))
            {
                var citations = p.Named(await sender.Send(new GetCitationsByIncidentQuery(incident.Id) { AsRecorded = true }, cancellationToken), c => c.Id);
                var facts = new Export.LinkedRecordFacts(db);
                await facts.LoadAsync(citations.Select(c => c.DefendantNameId), [], cancellationToken);
                blocks.Add(new ReportTable(["Citation", "Person", "Issued", "Status"],
                    citations.Select(c =>
                    {
                        var isJuvenile = Export.ExportContext.WasJuvenile(
                            [c.AtTimeOfName?.DateOfBirth, facts.BirthOf(c.DefendantNameId)], [c.IssueDate.Date, occurredDate], p.AdultCriminalAge);
                        juvenile |= isJuvenile;
                        return (IReadOnlyList<string?>)[OrHash(c.CitationNum, c.RecordNumber),
                            (pseudonyms.NameCell(c.DefendantNameId, ReportPrinter.PersonName(c.AtTimeOfName, c.DefendantName), c.AtTimeOfName?.DateOfBirth ?? facts.BirthOf(c.DefendantNameId))
                                ?? ReportPrinter.PersonName(c.AtTimeOfName, c.DefendantName)) + (isJuvenile ? " (JUVENILE)" : ""),
                            p.WallClock(c.IssueDate, c.IssuedAtZone, c.IssuedAtTimeUnknown), c.IsIssued ? "Issued" : "Pending"];
                    }).ToList(), "No citations linked."));
            }
            else
                notIncluded.Add(CitationsNotIncluded);

            if (blocks.Count > 0)
            {
                built.Add(new ReportSection(PrintSections.Links, "Arrests and citations", blocks));
                printed.Add((p.Can(Permissions.ArrestRead), p.Can(Permissions.CitationRead)) switch
                {
                    (true, true) => PrintSections.Links,
                    (true, false) => PrintSections.Links + ":arrests",
                    _ => PrintSections.Links + ":citations",
                });
            }
        }

        if (sections.Contains(PrintSections.Case))
        {
            var detail = await sender.Send(new GetCaseByIncidentQuery(incident.RecordNumber) { AsRecorded = true }, cancellationToken);
            built.Add(new ReportSection(PrintSections.Case, "Case", detail is null
                ? [new ReportNote("No case has been opened on this incident.")]
                : [new ReportFields([
                    new("Status", CaseStatuses.Label(detail.Summary.Status)),
                    new("Disposition", detail.Summary.Disposition is null ? null : CaseDispositions.Label(detail.Summary.Disposition)),
                    new("Investigator", detail.Summary.PrimaryInvestigatorName ?? "Unassigned"),
                    new("Unit", detail.Summary.AssignedUnitName),
                    new("Opened", p.Time(detail.Summary.OpenedAtUtc)),
                ])]));
            printed.Add(PrintSections.Case);
        }

        if (await p.PseudonymNoteAsync(pseudonyms, cancellationToken) is { } note)
            built[0] = built[0] with { Blocks = [note, .. built[0].Blocks] };
        return new RecordReportBody(RecordOutputs.IncidentReport, "Incident", incident.Id, incident.RecordNumber, "Incident report", $"Incident {number}",
            WatermarkOf(incident), built, printed, notIncluded, juvenile, attachedFiles, FilesWithheld: filesWithheld, AlsoNames: evidenceNamed);
    }

    /// <summary>What stands across every page of a report that is void, or that nobody has approved as it is.</summary>
    internal static string? WatermarkOf(IncidentDto incident) =>
        incident.IsVoided ? "VOID"
        : incident.Status == nameof(RecordStatus.Draft) ? "DRAFT"
        : incident.ReviewStatus is ReviewStatuses.Pending or ReviewStatuses.Returned or ReviewStatuses.Reopened or ReviewStatuses.Amended ? "NOT APPROVED"
        : null;

    /// <summary>What the property section says beside the evidence tags (roadmap 1.11).</summary>
    internal const string EvidenceNote = "Evidence: the tag, and where it stood when this was printed, of each item taken into evidence on this report that the printing person may see.";

    /// <summary>
    /// An item's tag and where it stands: one whose destruction still waits for its witness is not said to be in storage, nor one given back to its
    /// owner to be disposed of, as the evidence screens would say it to those who know the word.
    /// </summary>
    private static string EvidenceCell(EvidenceItemListItemDto item) => EvidencePaper.OrReportedMissing($"{item.TagNumber}, " + item switch
    {
        { Status: EvidenceStatus.InStorage, DisposedKind: not null } => $"recorded as destroyed, {EvidencePaper.NotConfirmedYet}",
        { Status: EvidenceStatus.Disposed } => "no longer in custody",
        // None is told by its tag alone here: the list leaves those out where it is asked for a report's.
        _ => EvidencePaper.StatusWord(item.Status!.Value).ToLowerInvariant(),
    }, item.PendingMissingEventId is not null);

    /// <summary>
    /// The evidence taken in on the incident that the printer may see, by the item's number on the report (roadmap 1.11), as the incident page's
    /// property section shows it: through the evidence list, so its permission, scope and agency apply. None without <c>evidence.read</c>, and the
    /// print then says nothing of evidence: it is another module's.
    /// </summary>
    private async Task<ILookup<int, EvidenceItemListItemDto>> EvidenceAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var items = new List<EvidenceItemListItemDto>();
        if (p.Can(Permissions.EvidenceRead))
        {
            PagedResult<EvidenceItemListItemDto> page;
            var number = 1;
            do
            {
                page = await sender.Send(new GetEvidenceItemsPageQuery(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: incidentId,
                    SortField: EvidenceListSortFields.Tag, SortDescending: false, PageNumber: number, PageSize: ListPaging.MaxPageSize), cancellationToken);
                items.AddRange(page.Items);
            }
            while (number++ < page.TotalPages);
        }
        return items.Where(i => i.ReportItemNumber is not null).ToLookup(i => i.ReportItemNumber!.Value);
    }

    /// <summary>Named as left out for a printer who cannot read arrests, whether or not any is linked.</summary>
    internal const string ArrestsNotIncluded = "Arrests (no permission)";

    /// <summary>Named as left out for a printer who cannot read citations, whether or not any is linked.</summary>
    internal const string CitationsNotIncluded = "Citations (no permission)";

    /// <summary>Who approved each approved supplement among <paramref name="narratives"/>, and when, from its link (1.1 PR 6).</summary>
    private async Task<IReadOnlyDictionary<Guid, (Guid By, DateTime At)>> SupplementApprovalsAsync(
        Guid incidentId, IReadOnlyList<NarrativeDto> narratives, CancellationToken cancellationToken)
    {
        var approved = narratives.Where(n => n.IsSupplement && n.SupplementReviewStatus == ReviewStatuses.Approved).Select(n => n.Id).ToList();
        if (approved.Count == 0)
            return new Dictionary<Guid, (Guid, DateTime)>();
        var rows = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId && l.IsSupplement && approved.Contains(l.NarrativeId)
                        && l.ApprovedByUserId != null && l.ApprovedAtUtc != null)
            .Select(l => new { l.NarrativeId, l.ApprovedByUserId, l.ApprovedAtUtc })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.NarrativeId, r => (r.ApprovedByUserId!.Value, r.ApprovedAtUtc!.Value));
    }

    /// <summary>
    /// Where a supplement stands in its own review, after its writer and date: nothing where the agency did not review it
    /// when it was written (<see cref="ReviewStatuses.NotRequired"/>), its approver where approved, and otherwise that it
    /// is not approved, so an unreviewed supplement on an approved report never reads as part of what was approved.
    /// </summary>
    internal static string SupplementStanding(string? reviewStatus, string? approvedBy) => reviewStatus switch
    {
        ReviewStatuses.Approved => approvedBy is null ? "; approved" : $"; approved by {approvedBy}",
        ReviewStatuses.Pending => "; waiting for supervisor review, not approved",
        ReviewStatuses.Returned => "; returned by the reviewer, not approved",
        ReviewStatuses.NotSubmitted => "; not submitted for supervisor review, not approved",
        _ => "",
    };

    /// <summary>"Dell Latitude 5440 (Computer hardware/software)", or the description alone, as the property screens name it.</summary>
    private static string ItemTitle(ReportPropertyDto x)
    {
        var what = string.Join(" ", new[] { x.Make, x.Model }.Where(v => !string.IsNullOrWhiteSpace(v)));
        return what.Length > 0 ? $"{what} ({x.PropertyDescriptionLabel})" : x.PropertyDescriptionLabel;
    }

    /// <summary>
    /// The serial as marked, or what its state says. A copy taken from a vehicle the reader may not see says so rather
    /// than "Unknown", which would read as a fact about the item. The owner-applied number follows when there is one.
    /// </summary>
    private static string SerialText(ReportPropertyDto x)
    {
        if (x.VehicleWithheld)
            return "Not shown";
        var serial = x.SerialNumberState switch
        {
            PropertySerialStates.Known => string.IsNullOrWhiteSpace(x.SerialNumberAsMarked) ? ReportPrinter.NoCode : x.SerialNumberAsMarked,
            PropertySerialStates.None => "None",
            _ => "Unknown",
        };
        return string.IsNullOrWhiteSpace(x.OwnerAppliedNumberAsMarked) ? serial : $"{serial} (owner-applied {x.OwnerAppliedNumberAsMarked})";
    }

    /// <summary>The value as the report records it, in whole dollars, as the incident page shows it.</summary>
    private static string ValueText(ReportPropertyDto x) =>
        x.IsValueUnknown ? "Unknown"
        : x.Value is { } value ? "$" + value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
        : "Not recorded";

    private static string? Joined(params string?[] parts)
    {
        var text = string.Join("; ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        return text.Length == 0 ? null : text;
    }

    private static string OrHash(string? number, long recordNumber) => string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number;

    internal static string? AgeText(ReportPersonDto x) =>
        x.AgeAtTime is { } age ? age.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : x.EstimatedAgeLow is { } low
            ? x.EstimatedAgeHigh is { } high && high != low ? $"{low}-{high} (est.)" : $"{low} (est.)"
        : x.EstimatedAgeHigh is { } onlyHigh ? $"up to {onlyHigh} (est.)"
        : null;

    /// <summary>
    /// The report's clearance for its front page: exceptionally (DE 4's reason and DE 5's date), by arrest (a live arrest
    /// linked and reported as its arrestee), or not cleared. Whether an arrest clears it is said only to a printer who can
    /// read arrests (roadmap 1.3); for anyone else it is "Not shown" unless it is cleared exceptionally.
    /// </summary>
    private async Task<string> ClearanceAsync(Guid incidentId, string? exceptional, DateOnly? exceptionalOn, ReportPrinter p, CancellationToken cancellationToken)
    {
        if (exceptional is not null)
            return $"Cleared exceptionally: {NibrsCodes.ClearedExceptionally.Describe(exceptional)}"
                   + (exceptionalOn is { } on ? $", {on.ToString("MM/dd/yyyy", System.Globalization.CultureInfo.InvariantCulture)}" : "");
        if (!db.Access.CanReadArrests || !p.Can(Permissions.ArrestRead))
            return "Not shown";
        var leavesOut = p.LeavesOut.ToList();
        if (await LiveIncidentLinks.Arrests(db).AnyAsync(l => l.IncidentId == incidentId && l.ReportAsArrestee && !leavesOut.Contains(l.ArrestId), cancellationToken))
            return "Cleared by arrest";
        // An arrest a restriction hides from the printer (roadmap 1.3) may clear it: the print says neither that it is
        // cleared nor that it is not, as CloseIncidentHandler words its refusal. A sealed one is not one of them (3.3 D25): to
        // whoever may not open it, it does not exist, so the report is printed as one that no arrest clears.
        var sealedRecords = SealedRecords.Ids(db);
        var arrestee = db.IncidentArrestLinks.AsNoTracking()
            .Where(l => l.IncidentId == incidentId && l.ReportAsArrestee && !sealedRecords.Contains(l.ArrestId)).Select(l => l.ArrestId);
        return await db.Arrests.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.Visibility]).AsNoTracking()
                .AnyAsync(a => arrestee.Contains(a.Id), cancellationToken)
            ? "Not shown"
            : "Not cleared";
    }
}

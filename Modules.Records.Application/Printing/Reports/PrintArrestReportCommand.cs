using Modules.Records.Domain.Entities;
using Modules.Records.Application.Abstractions.Audit;
using System.Globalization;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Mugshots.Queries.GetMugshotContent;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Prints an arrest report (1.7): front page with the person as at the arrest, the primary photo, charges, linked
/// incidents and narratives. Each section is read through the query the arrest page uses; a section the viewer may
/// not see is left out and named. The print is logged before it is returned. No SSN or licence number is printed.
/// </summary>
[RequiresPermission(Permissions.RecordsPrint)]
[Audited(AuditKind.Print)]
public sealed record PrintArrestReportCommand(
    Guid? Id = null, long? RecordNumber = null, IReadOnlyList<string>? Sections = null, string? Recipient = null)
    : IRequest<RecordReport>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(Id ?? Guid.Empty), .. RecordNumber is { } number ? [RecordTarget.ByNumber(InvolvementOwnerTypes.Arrest, number)] : Array.Empty<RecordTarget>()];

    /// <summary>The arrest printed, by whichever key the caller gave (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Id is { } id ? [AuditSubject.ById(AuditSubjects.Arrest, id)]
        : RecordNumber is { } number ? [AuditSubject.ByNumber(AuditSubjects.Arrest, number)]
        : [];
}

public sealed class PrintArrestReportValidator : AbstractValidator<PrintArrestReportCommand>
{
    public PrintArrestReportValidator()
    {
        RuleFor(x => x).Must(x => (x.Id is not null) ^ (x.RecordNumber is not null))
            .WithMessage("Name the arrest by its id or its record number, not both.");
        RuleForEach(x => x.Sections).Must(code => PrintSections.Arrest.Contains(code, StringComparer.OrdinalIgnoreCase))
            .WithMessage(code => $"'{code}' is not a section of the arrest report. Use {string.Join(", ", PrintSections.Arrest)}.");
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintArrestReportHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintArrestReportCommand, RecordReport>
{
    public async Task<RecordReport> Handle(PrintArrestReportCommand request, CancellationToken cancellationToken)
    {
        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        var body = await new ArrestReportBuilder(sender, db, tenant, currentUser, p).BuildAsync(request, cancellationToken);
        return await p.FinishAsync(body, request.Recipient, cancellationToken);
    }
}

/// <summary>
/// The arrest report's own words, read as the arrest page reads them, before anything is logged.
/// </summary>
internal sealed class ArrestReportBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    /// <summary>The largest photo drawn: the upload limit, so any stored photo prints.</summary>
    private const int MaxPhotoBytes = 5 * 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string[]> Needs = new Dictionary<string, string[]>
    {
        [PrintSections.Photo] = [Permissions.RecordsRead],
        [PrintSections.Charges] = [Permissions.ChargeRead],
        [PrintSections.Incidents] = [Permissions.IncidentRead],
        [PrintSections.Narratives] = [Permissions.RecordsRead],
        // Roadmap 1.8, D25: the files' index, read through the list the arrest page reads, which needs records.read.
        [PrintSections.Attachments] = [Permissions.RecordsRead],
    };

    public async Task<RecordReportBody> BuildAsync(PrintArrestReportCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.ArrestRead))
            throw new UnauthorizedAccessException("Printing an arrest needs permission to read arrests.");

        var arrest = request.Id is { } id
            ? await sender.Send(new GetArrestByIdQuery(id), cancellationToken)
            : await sender.Send(new GetArrestByRecordNumberQuery(request.RecordNumber!.Value), cancellationToken);
        if (arrest is null)
            throw new InvalidOperationException("Arrest record not found.");

        await p.LoadAsync(cancellationToken);
        var notIncluded = new List<string>();
        var sections = p.Sections(request.Sections, p.Settings.ArrestSections, PrintSections.Arrest, Needs, notIncluded);
        var number = string.IsNullOrWhiteSpace(arrest.ArrestNum) ? $"#{arrest.RecordNumber}" : arrest.ArrestNum;
        // Roadmap 1.19 PR 6 (D26): a victim's pseudonym in force on an incident the arrest is linked to replaces their name
        // on this print, the arrested person's included, and in its narratives; read to decide.
        var incidentIds = (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [arrest.Id], cancellationToken))[arrest.Id];
        var pseudonyms = await p.PseudonymsAsync(incidentIds.Select(i => (Guid?)i), cancellationToken);
        var personPseudonym = pseudonyms.NameCell(arrest.NameId, ReportPrinter.PersonName(arrest.AtTimeOfName, arrest.SuspectName),
            arrest.AtTimeOfName?.DateOfBirth);

        var person = arrest.AtTimeOfName;
        var age = PersonAge.On(person?.DateOfBirth, arrest.ArrestedAt.Date);
        // Marked juvenile by the export's fail-safe rule: either known date of birth (the snapshot, else the linked
        // name's), at the arrest, the primary incident's occurred date or a charge's offense date; or restricted as a juvenile's,
        // which counts every linked incident.
        var facts = new Export.LinkedRecordFacts(db);
        await facts.LoadAsync([arrest.NameId], [], cancellationToken, [arrest.Id]);
        var juvenile = facts.IsRestrictedAsJuvenile(arrest.Id) || Export.ExportContext.WasJuvenile(
            [person?.DateOfBirth, facts.BirthOf(arrest.NameId)], [arrest.ArrestedAt.Date, facts.ConductOfArrest(arrest.Id, p.Zone)],
            p.AdultCriminalAge);
        var location = await p.PlaceCellAsync(sender, arrest.LocationId, pseudonyms, cancellationToken);
        var names = await p.NamesAsync([arrest.CreatedBy], cancellationToken);
        // The person as at the arrest: the name the arrest copied, not the name record as it reads today.
        var personName = personPseudonym ?? ReportPrinter.PersonName(person, arrest.SuspectName);
        // Post-MVP item 1, PR 2: the officers of record, each with the name and badge they were named with.
        string? Officers(string role) => arrest.Officers.Where(o => o.Role == role) is var named && named.Any()
            ? string.Join("; ", named.Select(o => OfficerOfRecord.Describe(o.Name, o.BadgeNumber, o.OtherAgency)))
            : null;
        var transporting = Officers(OfficerOfRecordRoles.Transporting);
        var assisting = Officers(OfficerOfRecordRoles.Assisting);

        // Post-MVP item 5: the booking and tracking numbers, by the state's names; one that is not recorded has no line. They lead
        // to the person, so a pseudonym in force withholds them. The SID identifies the person in the state's criminal history
        // file: as the other identifiers, it is not on this report, but in the filing packet and a court order's return package.
        var tracking = await sender.Send(new GetArrestTrackingQuery(arrest.Id), cancellationToken);
        var custody = await sender.Send(new GetArrestCustodyQuery(arrest.Id) { AsRecorded = true }, cancellationToken);
        var custodyLabel = await ReportParts.LabelsAsync(db, tenant,
            [custody?.FacilityId, custody?.ReleaseMethodId, custody?.CountryId, custody?.Juvenile?.ProcessingOfficeId, custody?.Juvenile?.FacilityId],
            cancellationToken);
        ReportField[] Number(string label, string? value) =>
            value is null ? [] : [new ReportField(label, personPseudonym is null ? value : PseudonymSubstitution.WithheldCell)];

        var built = new List<ReportSection>
        {
            new(PrintSections.Front, "Arrest", [
                new ReportFields([
                    new("Arrest number", number),
                    new("Record", arrest.RecordNumber.ToString(CultureInfo.InvariantCulture)),
                    new("Status", arrest.Status),
                    new("Arrested", p.WallClock(arrest.ArrestedAt, arrest.ArrestedAtZone, arrest.ArrestedAtTimeUnknown)),
                    new("Location", location ?? (arrest.LocationId is null ? "Not recorded" : "Not shown")),
                    new("Arresting officer", Officers(OfficerOfRecordRoles.Arresting) ?? "Not named"),
                    .. transporting is not null ? [new ReportField("Transporting officer", transporting)] : Array.Empty<ReportField>(),
                    .. assisting is not null ? [new ReportField("Assisting officers", assisting)] : Array.Empty<ReportField>(),
                    new("Entered by", names.GetValueOrDefault(arrest.CreatedBy, "Unknown")),
                    new("Primary incident", arrest.PrimaryIncidentId is { } primaryId && p.LeavesOut.Contains(primaryId) ? null : arrest.PrimaryIncidentNum),
                    .. Number("Booking number", tracking?.BookingNumber),
                    .. Number(tracking?.Labels.StateTrackingNumber ?? "", tracking?.StateTrackingNumber),
                ]),
                .. custody?.Answer is null ? [] : new ReportBlock[]
                {
                    new ReportFields(CustodyLines.Of(custody, (at, zone) => p.WallClock(at, zone), custodyLabel, pseudonyms.Text, personPseudonym is not null)),
                },
                new ReportFields([
                    new("Person", personName + (juvenile ? " (JUVENILE)" : "")),
                    new("Date of birth", personPseudonym is null ? ReportPrinter.Date(person?.DateOfBirth) : PseudonymSubstitution.WithheldCell),
                    new("Age at arrest", age?.ToString(CultureInfo.InvariantCulture)),
                    new("Height", person?.HeightInches is { } h ? $"{h / 12}' {h % 12}\"" : null),
                    new("Weight", person?.WeightLbs is { } w ? $"{w} lb" : null),
                    new("Place of birth", person?.PlaceOfBirth),
                    new("Phone", personPseudonym is null && !pseudonyms.IsVictimPhone(person?.PrimaryPhone) ? person?.PrimaryPhone : PseudonymSubstitution.WithheldCell),
                ]),
            ]),
        };

        var photosNotPrinted = 0;
        var attachedFiles = 0;
        var filesWithheld = false;
        if (sections.Contains(PrintSections.Photo))
        {
            var mugshots = await sender.Send(new GetMugshotsByOwnerQuery(MugshotOwnerTypes.Arrest, arrest.Id), cancellationToken);
            var primary = mugshots.FirstOrDefault(m => m.IsPrimary) ?? mugshots.FirstOrDefault();
            photosNotPrinted = mugshots.Count;
            ReportBlock block = new ReportNote(primary is null ? "No photo." : "The photo could not be printed.");
            // A photo would show who the pseudonym stands for.
            if (personPseudonym is not null && primary is not null)
                block = new ReportNote("Photo withheld.");
            else if (primary is not null && primary.FileSizeBytes <= MaxPhotoBytes
                && await sender.Send(new GetMugshotContentQuery(primary.Id), cancellationToken) is { } content)
            {
                await using var stream = content.Content;
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                block = new ReportImage(buffer.ToArray(), $"Photo taken {p.AgencyDate(primary.CapturedAtUtc)}");
                photosNotPrinted--;
            }
            built.Add(new ReportSection(PrintSections.Photo, "Photo", [block]));
        }

        if (sections.Contains(PrintSections.Charges))
        {
            var charges = await sender.Send(new GetChargesByArrestQuery(arrest.Id), cancellationToken);
            var dps = p.State.HasDpsOffenseCodeList;
            var numbers = (tracking?.ChargeNumbers ?? []).ToDictionary(n => n.LineId, n => n.Numbers);
            string? Tracked(RecordChargeDto c) => c.ArrestLine is not { } line || !numbers.TryGetValue(line.LineId, out var suffixes) ? null
                : personPseudonym is null ? string.Join(", ", suffixes) : PseudonymSubstitution.WithheldCell;
            // The offense date and tracking columns only where a charge has one, so a print without them reads as it did.
            var dated = charges.Any(c => c.ArrestLine?.OffenseDate is not null);
            var tracked = charges.Any(c => Tracked(c) is not null);
            IReadOnlyList<string> headers =
            [
                "Charge", "Statute", "Level", .. dps ? ["DPS code"] : Array.Empty<string>(), "Counts",
                .. dated ? ["Offense date"] : Array.Empty<string>(),
                .. tracked ? [tracking!.Labels.ShortChargeNumber] : Array.Empty<string>(),
            ];
            built.Add(new ReportSection(PrintSections.Charges, "Charges", [
                new ReportTable(headers, charges.Select(c => (IReadOnlyList<string?>)
                [
                    c.ArrestLine?.FamilyViolence is true ? $"{c.OffenseName} (family violence)" : c.OffenseName, c.StatuteLabel, c.LevelLabel,
                    .. dps ? [string.IsNullOrWhiteSpace(c.DpsOffenseCode) ? ReportPrinter.NoCode : c.DpsOffenseCode] : Array.Empty<string?>(),
                    (c.ArrestLine?.Counts ?? 1).ToString(CultureInfo.InvariantCulture),
                    .. dated ? [c.ArrestLine?.OffenseDate is { } on ? on.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) : ""] : Array.Empty<string?>(),
                    .. tracked ? [Tracked(c) ?? ""] : Array.Empty<string?>(),
                ]).ToList(), "No charges linked."),
            ]));
        }

        if (sections.Contains(PrintSections.Incidents))
        {
            var incidents = p.Named(await sender.Send(new GetIncidentsByArrestQuery(arrest.Id), cancellationToken), i => i.IncidentId);
            built.Add(new ReportSection(PrintSections.Incidents, "Incidents", [
                new ReportTable(["Incident", "Record", "Linked"],
                    incidents.Select(i => (IReadOnlyList<string?>)[i.IncidentNum, i.IncidentRecordNumber.ToString(CultureInfo.InvariantCulture),
                        p.Time(i.LinkedAtUtc)]).ToList(), "No incidents linked."),
            ]));
        }

        if (sections.Contains(PrintSections.Narratives))
        {
            var narratives = await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrest.Id) { AsRecorded = true }, cancellationToken);
            var authors = await p.NamesAsync(narratives.Select(n => n.CreatedBy), cancellationToken);
            // In the narratives' display order, as on the arrest page.
            var blocks = narratives.Select(n => (ReportBlock)new ReportText(
                $"{Narratives.NarrativeKindChoice.Heading(n.IsSupplement, n.Kind)}: {pseudonyms.Text(n.Title)}",
                $"{authors.GetValueOrDefault(n.CreatedBy, "Unknown")}, {p.Time(n.CreatedAtUtc)}", pseudonyms.Text(n.Content)!)).ToList();
            // Post-MVP item 12, PR 2: an affidavit is a document of its own, so this report names each with its state, not its text.
            var affidavits = await Arrests.Affidavits.AffidavitLines.OfArrestAsync(db, arrest.Id, p.State.Affidavit.Title, p.Time, cancellationToken);
            blocks.AddRange(affidavits.Select(line => new ReportNote(line)));
            built.Add(new ReportSection(PrintSections.Narratives, "Narratives", blocks.Count > 0 ? blocks : [new ReportNote("No narratives.")]));
        }

        if (sections.Contains(PrintSections.Attachments))
        {
            // Roadmap 1.8, D25: the arrest's own files as an index, each withheld from a printer the pseudonym rule withholds it
            // from (D12: a pseudonym in force on any incident the arrest is linked to), removed ones left out.
            var files = await AttachmentIndex.ReadAsync(sender, db, tenant.GetAgencyId(), AttachmentOwnerTypes.Arrest, arrest.Id, cancellationToken);
            built.Add(AttachmentPrintSection.Build(files, p, pseudonyms));
            attachedFiles = files.Count;
            filesWithheld = files.Any(f => f.Withheld);
        }

        if (await p.PseudonymNoteAsync(pseudonyms, cancellationToken) is { } note)
            built[0] = built[0] with { Blocks = [note, .. built[0].Blocks] };
        var printed = built.Select(s => s.Code).Where(c => c != PrintSections.Front).ToList();
        return new RecordReportBody(RecordOutputs.ArrestReport, "Arrest", arrest.Id, arrest.RecordNumber, "Arrest report", $"Arrest {number}",
            arrest.Status == nameof(RecordStatus.Draft) ? "DRAFT" : null, built, printed, notIncluded, juvenile,
            attachedFiles, photosNotPrinted, filesWithheld, NamesWithheld: custody?.Juvenile?.NamesWithheld ?? false);
    }
}

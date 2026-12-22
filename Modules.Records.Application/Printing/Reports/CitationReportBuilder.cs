using System.Globalization;
using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Charges.Queries.GetChargesByCitation;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// A citation's own words, as its page reads them, for a court order's return package (roadmap 1.20 PR 4). A citation has no
/// report print of its own: what the agency hands out is the state's form, which leaves out the narratives, the linked
/// incidents and the files.
/// </summary>
internal sealed partial class CitationReportBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    public async Task<RecordReportBody> BuildAsync(Guid citationId, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.CitationRead))
            throw new UnauthorizedAccessException("Printing a citation needs permission to read citations.");
        var c = await sender.Send(new GetCitationByIdQuery(citationId), cancellationToken)
            ?? throw new InvalidOperationException("Citation record not found.");

        await p.LoadAsync(cancellationToken);
        var number = string.IsNullOrWhiteSpace(c.CitationNum) ? $"#{c.RecordNumber}" : c.CitationNum;
        // Roadmap 1.19 PR 6 (D26): as on the arrest report, a victim's pseudonym in force on an incident the citation is linked
        // to replaces their name here, the cited person's included.
        var incidentIds = (await PrintPseudonyms.IncidentsOfCitationsAsync(db, [c.Id], cancellationToken))[c.Id];
        var pseudonyms = await p.PseudonymsAsync(incidentIds.Select(i => (Guid?)i), cancellationToken);
        var person = c.AtTimeOfName;
        var personName = ReportPrinter.PersonName(person, c.DefendantName);
        var pseudonym = pseudonyms.NameCell(c.DefendantNameId, personName, person?.DateOfBirth);
        string? Kept(string? value) => pseudonym is null ? value : PseudonymSubstitution.WithheldCell;

        var facts = new Export.LinkedRecordFacts(db);
        await facts.LoadAsync([c.DefendantNameId], incidentIds.Select(i => (Guid?)i), cancellationToken);
        // The exports' rule: either known date of birth, on the day of the citation or of an incident it is linked to.
        var juvenile = Export.ExportContext.WasJuvenile(
            [person?.DateOfBirth, facts.BirthOf(c.DefendantNameId)],
            [c.IssueDate.Date, .. incidentIds.Select(i => facts.OccurredOn(i, p.Zone))], p.AdultCriminalAge);

        string? location = null;
        if (c.LocationId is { } locationId && p.Can(Permissions.LocationRead)
            && await sender.Send(new GetLocationByIdQuery(locationId), cancellationToken) is { } loc)
            location = $"{LocationAddressFormatter.StreetLine(loc)}, {loc.City}";
        var labels = await LabelsAsync([c.CourtId, person?.DriversLicenseStateId, c.Vehicle?.PlateStateId], cancellationToken);
        string? Label(Guid? id) => id is { } key ? labels.GetValueOrDefault(key) : null;
        var enteredBy = (await p.NamesAsync([c.CreatedBy], cancellationToken)).GetValueOrDefault(c.CreatedBy, "Unknown");

        var front = new List<ReportBlock>
        {
            new ReportFields([
                new("Citation number", number),
                new("Record", c.RecordNumber.ToString(CultureInfo.InvariantCulture)),
                new("Status", c.IsIssued ? "Issued" : "Pending"),
                new("Issued", p.WallClock(c.IssueDate, c.IssuedAtZone, c.IssuedAtTimeUnknown)),
                new("Location", pseudonyms.IsVictimAddress(c.LocationId, location) ? PseudonymSubstitution.WithheldCell
                    : location ?? (c.LocationId is null ? "Not recorded" : "Not shown")),
                new("Officer", c.OfficerProfile is { } o ? Joined(", ", o.OfficerName, o.Title, o.BadgeOrIdentifier) : null),
                new("Entered by", enteredBy),
                new("Court", Label(c.CourtId)),
                new("Description", pseudonyms.Text(c.Description)),
            ]),
            new ReportFields([
                new("Person", (pseudonym ?? personName) + (juvenile ? " (JUVENILE)" : "")),
                new("Date of birth", Kept(ReportPrinter.Date(person?.DateOfBirth))),
                new("Driver's license", Kept(Joined(" ", Label(person?.DriversLicenseStateId), person?.DriversLicenseNumber))),
                new("Address", pseudonyms.IsVictimAddress(person?.PrimaryAddress?.LocationId, person?.PrimaryAddress?.Address)
                    ? PseudonymSubstitution.WithheldCell : Kept(person?.PrimaryAddress?.Address)),
                new("Phone", pseudonyms.IsVictimPhone(person?.PrimaryPhone) ? PseudonymSubstitution.WithheldCell : Kept(person?.PrimaryPhone)),
            ]),
        };
        if (c.Vehicle is { } v)
            front.Add(new ReportFields([
                new("Vehicle", Joined(" ", v.ModelYear?.ToString(CultureInfo.InvariantCulture), v.Color, v.Make, v.Style)),
                new("Plate", Joined(" ", Label(v.PlateStateId), v.PlateNumber, v.PlateYear?.ToString(CultureInfo.InvariantCulture))),
                new("Commercial vehicle", v.IsCommercial ? "Yes" : "No"),
                new("Hazardous material", v.CarriesHazardousMaterial ? "Yes" : "No"),
            ]));
        if (c.OffenseDetails is { } d)
            front.Add(new ReportFields([
                new("Violation", pseudonyms.Text(d.PrimaryViolationDescription)),
                new("Section", d.ViolationSection),
                new("Speed", d.SpeedMph is { } speed ? $"{speed} mph{(d.ZoneMph is { } zone ? $" in a {zone} mph zone" : "")}" : null),
                new("Marked", c.ViolationFlags is { Count: > 0 } flags ? string.Join(", ", flags.Select(f => Words(f.Key.ToString()))) : null),
                new("Other violations", pseudonyms.Text(d.NarrativeOtherViolations)),
                new("Occurred at", pseudonyms.Text(d.OccurredAtText)),
                new("Court appearance", d.CourtAppearanceDateTime is { } at ? p.WallClock(at, c.CourtAppearanceZone) : null),
                new("Bond", pseudonyms.Text(d.AcceptedBondNotes)),
                new("Receipt number", d.ReceiptNumber),
                new("Docket", c.TexasDetails is { } tx ? Joined(", page ", tx.DocketNumber, tx.PageNumber) : null),
            ]));

        var charges = await sender.Send(new GetChargesByCitationQuery(c.Id), cancellationToken);
        var incidents = await sender.Send(new GetIncidentsByCitationQuery(c.Id), cancellationToken);
        var narratives = await sender.Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Citation, c.Id) { AsRecorded = true }, cancellationToken);
        var authors = await p.NamesAsync(narratives.Select(n => n.CreatedBy), cancellationToken);
        var files = await AttachmentIndex.ReadAsync(sender, db, tenant.GetAgencyId(), AttachmentOwnerTypes.Citation, c.Id, cancellationToken);
        if (await p.PseudonymNoteAsync(pseudonyms, cancellationToken) is { } note)
            front.Insert(0, note);

        IReadOnlyList<ReportSection> built =
        [
            new(PrintSections.Front, "Citation", front),
            new(PrintSections.Charges, "Charges", [
                new ReportTable(["Charge", "Statute", "Level"],
                    charges.Select(x => (IReadOnlyList<string?>)[x.OffenseName, x.StatuteLabel, x.LevelLabel]).ToList(), "No charges linked."),
            ]),
            new(PrintSections.Incidents, "Incidents", [
                new ReportTable(["Incident", "Record", "Linked"],
                    incidents.Select(i => (IReadOnlyList<string?>)[i.IncidentNum, i.IncidentRecordNumber.ToString(CultureInfo.InvariantCulture),
                        p.Time(i.LinkedAtUtc)]).ToList(), "No incidents linked."),
            ]),
            new(PrintSections.Narratives, "Narratives", narratives.Count == 0 ? [new ReportNote("No narratives.")]
                : narratives.Select(n => (ReportBlock)new ReportText(
                    $"{(n.IsSupplement ? "Supplement" : "Narrative")}: {pseudonyms.Text(n.Title)}",
                    $"{authors.GetValueOrDefault(n.CreatedBy, "Unknown")}, {p.Time(n.CreatedAtUtc)}", pseudonyms.Text(n.Content)!)).ToList()),
            AttachmentPrintSection.Build(files, p, pseudonyms),
        ];
        return new RecordReportBody(null, "Citation", c.Id, c.RecordNumber, "Citation", $"Citation {number}", c.IsIssued ? null : "DRAFT", built,
            built.Select(s => s.Code).Where(code => code != PrintSections.Front).ToList(), [], juvenile, files.Count,
            FilesWithheld: files.Any(f => f.Withheld));
    }

    /// <summary>The picklist labels of the codes the citation carries, retired ones included: it was written with them.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> LabelsAsync(IEnumerable<Guid?> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();
        var jurisdictionId = tenant.GetJurisdictionId();
        return await db.PicklistItems.AsNoTracking().Where(i => i.JurisdictionId == jurisdictionId && ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Label, cancellationToken);
    }

    private static string? Joined(string separator, params string?[] parts)
    {
        var kept = parts.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        return kept.Count == 0 ? null : string.Join(separator, kept);
    }

    /// <summary>A box ticked on the citation, in words: "ImproperLeftTurn" is "Improper left turn".</summary>
    private static string Words(string key)
    {
        var words = Capital().Replace(key, " $1").Trim().ToLowerInvariant();
        return words.Length == 0 ? key : char.ToUpperInvariant(words[0]) + words[1..];
    }

    [GeneratedRegex("([A-Z])")]
    private static partial Regex Capital();
}

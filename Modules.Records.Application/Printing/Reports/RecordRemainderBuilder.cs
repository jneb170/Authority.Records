using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Charges.Queries.GetChargesByArrest;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// What a record holds that its own report leaves out, for a court order's return package (roadmap 1.20 PR 4, D14): the report
/// is written for a reader who can open the record, and the court's copy is all there is once the record is removed. So a report's
/// vehicles, the whole of what it says of a person or an item, an arrest's full copy of the person arrested, a filing's charges
/// and disclosures, and the profile of a name record, are printed in a section of their own after the report.
/// </summary>
/// <remarks>
/// The package asks first for the read of every kind of record, for the whole agency; the people, vehicles, property and places on
/// a report are read by modules no agency can switch off. A field added to one of the shapes read here is added here too, or the court is not given it
/// (<c>CourtOrderReturnPackageContentTests</c> counts their fields). Pseudonyms stand in for a protected victim as in the reports.
/// </remarks>
internal sealed class RecordRemainderBuilder(
    ISender sender, IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ReportPrinter p)
{
    /// <summary>The section's code. No print offers it, so it is never in a setting or the output log.</summary>
    public const string Section = "also-held";

    /// <summary>What a report says of a part it could not read: the package is then refused.</summary>
    private const string NotAvailable = " (not available)";

    private readonly List<ReportBlock> _blocks = [];
    private readonly List<string> _notIncluded = [];
    private bool _juvenile;

    /// <summary>The report with the rest of its record after it, or as it was when nothing is left to add.</summary>
    public async Task<RecordReportBody> CompleteAsync(RecordReportBody body, CancellationToken cancellationToken)
    {
        await p.LoadAsync(cancellationToken);
        switch (body.RecordType)
        {
            case AuditSubjects.Arrest:
                var ofArrest = (await PrintPseudonyms.IncidentsOfArrestsAsync(db, [body.RecordId], cancellationToken))[body.RecordId];
                await ArrestAsync(body.RecordId, await p.PseudonymsAsync(ofArrest.Cast<Guid?>(), cancellationToken), cancellationToken);
                await InvolvedAsync(InvolvementOwnerTypes.Arrest, body.RecordId, ofArrest, cancellationToken);
                break;
            case AuditSubjects.Citation:
                await CitationAsync(body.RecordId, cancellationToken);
                await InvolvedAsync(InvolvementOwnerTypes.Citation, body.RecordId,
                    (await PrintPseudonyms.IncidentsOfCitationsAsync(db, [body.RecordId], cancellationToken))[body.RecordId], cancellationToken);
                break;
            case AuditSubjects.Incident:
                await InvolvedAsync(InvolvementOwnerTypes.Incident, body.RecordId, [body.RecordId], cancellationToken);
                break;
            case AuditSubjects.Case:
                await CaseAsync(body.RecordId, cancellationToken);
                break;
            case AuditSubjects.Name:
                await NameAsync(body.RecordId, cancellationToken);
                break;
        }
        return body with
        {
            Sections = _blocks.Count == 0 ? body.Sections : [.. body.Sections, new ReportSection(Section, "Also held on this record", _blocks)],
            NotIncluded = [.. body.NotIncluded.Union(_notIncluded)],
            ContainsJuvenile = body.ContainsJuvenile || _juvenile,
        };
    }

    /// <summary>The arrest's type, and its whole copy of the person arrested, of which the report prints a few fields.</summary>
    private async Task ArrestAsync(Guid arrestId, PseudonymSubstitution pseudonyms, CancellationToken cancellationToken)
    {
        if (await sender.Send(new GetArrestByIdQuery(arrestId) { AsRecorded = true }, cancellationToken) is not { } arrest)
        {
            _notIncluded.Add("The arrest's details" + NotAvailable);
            return;
        }
        var person = arrest.AtTimeOfName;
        var label = await ReportParts.LabelsAsync(db, tenant, [arrest.ArrestTypeId, .. ReportParts.PersonCopyLabels(person)], cancellationToken);
        var name = ReportPrinter.PersonName(person, arrest.SuspectName);
        var pseudonym = pseudonyms.NameCell(arrest.NameId, name, person?.DateOfBirth);
        Add(
        [
            new("Arrest type", label(arrest.ArrestTypeId)),
            new("Marked final", arrest.IsFinalized ? "Yes" : "No"),
            new("Entered", p.Time(arrest.CreatedAtUtc)),
            new("From a motor vehicle stop", YesNo(arrest.FromMotorVehicleStop)),
        ]);
        // The report prints a charge's family violence only where it is said to involve it (post-MVP item 5).
        var charges = await sender.Send(new GetChargesByArrestQuery(arrestId), cancellationToken);
        Add([.. charges.Where(c => c.ArrestLine?.FamilyViolence is not null)
            .Select(c => new ReportField($"Charge {c.ArrestLine!.Sequence}, {c.OffenseName}: family violence", YesNo(c.ArrestLine.FamilyViolence)))]);
        if (await sender.Send(new GetArrestTrackingQuery(arrestId), cancellationToken) is { } tracking)
        {
            if (tracking.StateIdNumber is { } stateId)
                Add([new(tracking.Labels.StateIdNumber, pseudonym is null ? stateId : PseudonymSubstitution.WithheldCell)]);
            // What the jail's system says of the arrest goes with it too (1G.0 PR 13b). The report leaves it out: it is not the agency's word. A booking number leads to
            // the person, so it is withheld where the report withholds the agency's own.
            Add([.. tracking.SaidByOthers.Select(s => s.Kind == InterfaceReferenceKind.BookingNumber
                ? new ReportField($"{s.Source}: booking number", pseudonym is null ? $"{s.Value}, since {p.Time(s.AsOfUtc)}" : PseudonymSubstitution.WithheldCell)
                : new ReportField($"{s.Source}: custody status", $"{s.Value}, since {p.Time(s.AsOfUtc)}"))]);
        }
        Add([new("Person arrested", pseudonym ?? name), .. ReportParts.PersonCopy(person, label, pseudonyms, withheld: pseudonym is not null)]);
    }

    /// <summary>What a citation says beside its printed form: whether it came from a motor vehicle stop.</summary>
    private async Task CitationAsync(Guid citationId, CancellationToken cancellationToken)
    {
        if (await sender.Send(new GetCitationByIdQuery(citationId) { AsRecorded = true }, cancellationToken) is not { } citation)
        {
            _notIncluded.Add("The citation's details" + NotAvailable);
            return;
        }
        Add([new("From a motor vehicle stop", YesNo(citation.FromMotorVehicleStop))]);
    }

    /// <summary>The people, vehicles, property and places on a report, each with everything the report says of it.</summary>
    /// <param name="incidents">Those whose pseudonyms it is printed under.</param>
    private async Task InvolvedAsync(string ownerType, Guid ownerId, IReadOnlyList<Guid> incidents, CancellationToken cancellationToken)
    {
        var persons = await sender.Send(new GetReportPersonsQuery(ownerType, ownerId) { AsRecorded = true }, cancellationToken);
        var vehicles = (await sender.Send(new GetReportVehiclesQuery(ownerType, ownerId) { AsRecorded = true }, cancellationToken))?.Vehicles;
        var property = await sender.Send(new GetReportPropertyQuery(ownerType, ownerId) { AsRecorded = true }, cancellationToken);
        if (vehicles is null || property is null)
        {
            _notIncluded.Add("Vehicles and property" + NotAvailable);
            return;
        }
        // Neither a vehicle nor an item keeps a copy of its driver or owner: they are asked about by their record, as the screens ask.
        List<Guid?> driversAndOwners = [.. vehicles.SelectMany(v => new[] { v.DriverNameId, v.OwnerNameId }), .. property.Select(x => x.OwnerNameId)];
        var pseudonyms = await p.PseudonymsAsync(incidents.Cast<Guid?>(), cancellationToken, asking: driversAndOwners);
        var places = await db.LocationInvolvements.AsNoTracking().Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId)
            .OrderBy(x => x.RoleId).ThenBy(x => x.SequenceNumber)
            .Select(x => new { x.LocationId, x.RoleId, x.SequenceNumber, x.InvolvedOn }).ToListAsync(cancellationToken);

        foreach (var x in persons.People)
        {
            var s = x.Snapshot;
            var pseudonym = pseudonyms.NameCell(x.NameId, s?.DisplayName, s?.DateOfBirth);
            string? Kept(string? value) => pseudonym is null || string.IsNullOrWhiteSpace(value) ? value : PseudonymSubstitution.WithheldCell;
            var juvenile = p.IsJuvenile(x.AgeAtTime, x.EstimatedAgeLow, x.EstimatedAgeHigh);
            _juvenile |= juvenile;
            Add(
            [
                new($"{x.RoleLabel ?? "Person"} {x.SequenceNumber}", (pseudonym ?? s?.DisplayName ?? "Person") + (juvenile ? " (JUVENILE)" : "")),
                new("Suffix", Kept(s?.Suffix)),
                new("Date of birth", Kept(ReportPrinter.Date(s?.DateOfBirth))),
                new("Age", IncidentReportBuilder.AgeText(x)),
                new("Sex", s?.Sex),
                new("Race", s?.Race),
                new("Ethnicity", s?.Ethnicity),
                new("Height", ReportParts.Height(s?.HeightInches)),
                new("Weight", ReportParts.Weight(s?.WeightLbs)),
                new("Hair", s?.HairColor),
                new("Eyes", s?.EyeColor),
                new("Skin tone", s?.SkinTone),
                new("Unidentified", s is { IsUnidentified: true } ? "Yes" : null),
                new("Address", Kept(pseudonyms.AddressCell(null, s?.Address))),
                new("Phone", pseudonyms.IsVictimPhone(s?.Phone) ? PseudonymSubstitution.WithheldCell : Kept(ReportParts.Joined(" ext. ", s?.Phone, s?.PhoneExtension))),
                new("On the report since", p.Time(x.LinkedAtUtc)),
                new("Date", ReportPrinter.Date(x.InvolvedOn)),
                new("Statement taken", YesNo(x.StatementTaken)),
                new("Description then", pseudonyms.Text(x.DescriptionAtTime)),
            ]);
        }

        var people = await PeopleAsync(driversAndOwners, pseudonyms, cancellationToken);
        var label = await ReportParts.LabelsAsync(db, tenant,
        [
            .. property.Select(x => x.ValueSourceId), .. property.SelectMany(x => x.DrugLines).SelectMany(d => new Guid?[] { d.DrugTypeId, d.MeasurementId }),
            .. places.Select(x => (Guid?)x.RoleId),
        ], cancellationToken);

        // A vehicle that leads back to a victim here is described without its numbers (the owner's ruling of 23 December 2026).
        var vehicleOf = pseudonyms.IsNothing ? new Dictionary<Guid, Guid?>()
            : await VictimVehicles.OfPropertyAsync(db, property.Select(x => x.PropertyItemId).OfType<Guid>().Distinct().ToList(), cancellationToken);
        foreach (var v in vehicles)
        {
            var ofVictim = pseudonyms.IsVictimVehicle(v.VehicleId, v.PlateNumber, v.Vin);
            string? Number(string? value) => ofVictim && !string.IsNullOrWhiteSpace(value) ? PseudonymSubstitution.WithheldCell : value;
            Add(
            [
                new($"Vehicle {v.VehicleNumber}", ReportParts.Joined(" ", v.ModelYear?.ToString(CultureInfo.InvariantCulture), v.PrimaryColorLabel ?? v.PrimaryColorCode,
                    v.SecondaryColorLabel ?? v.SecondaryColorCode, v.MakeLabel ?? v.MakeCode, v.Model ?? v.ModelCode, v.StyleLabel ?? v.StyleCode) ?? "Not described"),
                new("Role", string.IsNullOrWhiteSpace(v.RoleLabel) ? "Role not recorded" : v.RoleLabel),
                new("Date", ReportPrinter.Date(v.InvolvedOn)),
                new("Type", v.VehicleTypeLabel ?? v.VehicleTypeCode),
                new("VIN", Number(v.Vin) ?? "Unknown"),
                new("VIN checks", v.VinWarnings.Count == 0 ? null : string.Join(", ", v.VinWarnings)),
                new("Plate", Number(ReportParts.Joined(" ", v.PlateStateCode, v.PlateNumber, v.PlateTypeCode,
                    v.PlateIsNonExpiring ? "non-expiring" : v.PlateExpiryYear?.ToString(CultureInfo.InvariantCulture)))),
                new("Owner-applied number", Number(v.OwnerAppliedNumberAsMarked)),
                new("Features", pseudonyms.Text(v.Features)),
                new("Driver", people(v.DriverNameId)),
                new("Owner", people(v.OwnerNameId)),
                new("Commercial vehicle", v.IsCommercial ? "Yes" : "No"),
                new("Hazardous material", v.CarriesHazardousMaterial ? "Yes" : "No"),
                new("Damage", pseudonyms.Text(v.Damage)),
                new("Remarks", pseudonyms.Text(v.Remarks)),
            ]);
        }

        foreach (var x in property)
        {
            var place = await ReportParts.PlaceAsync(sender, p, x.LocationId, cancellationToken);
            var ofVictim = pseudonyms.IsVictimVehicle(x.PropertyItemId is { } id ? vehicleOf.GetValueOrDefault(id) : null, vin: x.SerialNumberAsMarked);
            Add(
            [
                new($"Item {x.ItemNumber}", x.PropertyDescriptionLabel),
                new("Role", string.IsNullOrWhiteSpace(x.RoleLabel) ? "Role not recorded" : x.RoleLabel),
                new("Date", ReportPrinter.Date(x.InvolvedOn)),
                new("Article type", x.ArticleTypeCode),
                new("Make and model", ReportParts.Joined(" ", x.Make, x.Model)),
                new("Gun make", x.GunMakeCode),
                new("Caliber", x.Caliber),
                new("Color", x.Color),
                new("Description", pseudonyms.Text(x.Description)),
                new("Serial number", ofVictim ? PseudonymSubstitution.WithheldCell : x.SerialNumberAsMarked ?? x.SerialNumberState),
                new("Owner-applied number", ofVictim && x.OwnerAppliedNumberAsMarked is not null ? PseudonymSubstitution.WithheldCell : x.OwnerAppliedNumberAsMarked),
                new("Quantity", x.Quantity?.ToString("N0", CultureInfo.InvariantCulture)),
                new("Value", x.IsValueUnknown ? "Unknown" : x.Value is { } value ? "$" + value.ToString("N0", CultureInfo.InvariantCulture) : null),
                new("Value given by", label(x.ValueSourceId)),
                new("Place", Place(x.LocationId, place, pseudonyms)),
                new("Owner", people(x.OwnerNameId)),
                new("Drugs", x.DrugLines.Count == 0 ? null : string.Join("; ", x.DrugLines.Select(d =>
                    ReportParts.Joined(" ", $"{label(d.DrugTypeId) ?? d.DrugTypeCode}:", d.Quantity?.ToString(CultureInfo.InvariantCulture) ?? "quantity unknown",
                        label(d.MeasurementId) ?? d.MeasurementCode)))),
                new("Remarks", pseudonyms.Text(x.Remarks)),
            ]);
        }

        foreach (var x in places)
            Add(
            [
                new($"{label(x.RoleId) ?? "Place"} {x.SequenceNumber}",
                    Place(x.LocationId, await ReportParts.PlaceAsync(sender, p, x.LocationId, cancellationToken), pseudonyms)),
                new("Date", ReportPrinter.Date(x.InvolvedOn)),
            ]);
    }

    /// <summary>What the case report leaves out: each filing whole, the earlier solvability assessments, and how each task and struck entry ended.</summary>
    private async Task CaseAsync(Guid caseId, CancellationToken cancellationToken)
    {
        var detail = await sender.Send(new GetCaseByIdQuery(caseId) { AsRecorded = true }, cancellationToken);
        var filings = await sender.Send(new GetCaseFilingsQuery(caseId) { AsRecorded = true }, cancellationToken);
        if (detail is null || filings is null)
        {
            _notIncluded.Add("The case's filings and tasks" + NotAvailable);
            return;
        }
        if (filings.Filings.Any(f => f.NamesHiddenArrest))
            _notIncluded.Add(currentUser.HasPermission(Permissions.ArrestRead) ? "The arrest of a filing" + NotAvailable : "The arrest of a filing (no permission)");
        var pseudonyms = await p.PseudonymsAsync([detail.Summary.IncidentId], cancellationToken, asking: filings.Filings.Select(f => (Guid?)f.DefendantNameId));
        var dps = p.State.HasDpsOffenseCodeList;
        foreach (var f in filings.Filings.OrderBy(f => f.Number))
            Add(
            [
                new($"Filing {f.Number}", f.StatusLabel),
                // Called after the defendant, whose name the case report prints, surname first, unless that is a victim's (CaseFilingPseudonyms.CaseNumber).
                new("Prosecutor's case number", pseudonyms.TextWithCodes(
                    f.ProsecutorCaseNumber, calledAfter: pseudonyms.VictimNamed(f.DefendantNameId, f.DefendantName, dateOfBirth: null) is null ? f.DefendantName?.Split(',')[0] : null)),
                new("Arrest", ReportParts.Joined(", ", f.ArrestNum, f.ArrestedAtUtc is { } arrested ? p.Time(arrested) : null)),
                new("Custody", f.CustodyLabel),
                new("Drafted", By(f.DraftedAtUtc, f.DraftedByName)),
                new("Filed", ReportParts.Joined(", ", By(f.FiledAtUtc, f.FiledByName), f.MethodLabel)),
                new("Decided", By(f.DecidedAtUtc, f.DecidedByName)),
                new("Decision note", pseudonyms.Text(ReportParts.Joined(". ", f.DeclineReasonLabel, f.DecisionNote))),
                new("Refiles", f.RefilesNumber is { } earlier ? Text($"Filing {earlier}") : null),
                new("Charges", Charges(f.Charges)),
                new("Charges accepted", Charges(f.AcceptedCharges)),
                new("Checklist", f.Checklist.Count == 0 ? null : string.Join("; ", f.Checklist.Select(c =>
                    $"{c.Label}: {ReportParts.Joined(", ", c.AnswerLabel, pseudonyms.Text(c.Note))}"))),
                new("Disclosures", f.Disclosures.Count == 0 ? null : string.Join("; ", f.Disclosures.OrderBy(d => d.Number).Select(d =>
                    Text($"{d.Number}: {By(d.DisclosedAtUtc, d.CertifiedByName)}, {d.ItemCount} items")))),
            ]);

        // The report shows the assessment that stands.
        if (detail.Solvability is { Earlier.Count: > 0 } solvability)
            _blocks.Add(new ReportTable(["Earlier solvability assessment", "Score", "Factors"], solvability.Earlier.Select(a => (IReadOnlyList<string?>)[
                By(a.AssessedOnUtc, a.AssessedByName), Text($"{a.Score}"), string.Join("; ", a.Factors.Select(SolvabilityFactors.Label))]).ToList()));
        if (detail.Tasks.Count > 0)
            _blocks.Add(new ReportTable(["Task", "Assigned", "Completed", "Cancelled"], detail.Tasks.Select(t => (IReadOnlyList<string?>)[
                t.TypeLabel, By(t.AssignedOnUtc, t.AssignedByName), By(t.CompletedOnUtc, t.CompletedByName),
                ReportParts.Joined(". ", By(t.CancelledOnUtc, t.CancelledByName), pseudonyms.Text(t.CancelReason))]).ToList()));
        if (detail.Activities.Count > 0)
            _blocks.Add(new ReportTable(["Activity", "Performed", "Logged", "Narrative", "Struck"],
                Enumerable.Reverse(detail.Activities).Select(a => (IReadOnlyList<string?>)[
                    a.TypeLabel, p.Time(a.PerformedOnUtc), p.Time(a.LoggedOnUtc), pseudonyms.Text(a.NarrativeTitle),
                    ReportParts.Joined(". ", By(a.StruckOnUtc, a.StruckByName), pseudonyms.Text(a.StrikeReason))]).ToList()));

        string? By(DateTime? utc, string? name) => utc is { } at ? ReportParts.Joined(", ", p.Time(at), name) : null;

        string? Charges(IReadOnlyList<CaseFilingChargeDto> charges) => charges.Count == 0 ? null
            : string.Join("; ", charges.OrderBy(c => c.Sequence).Select(c =>
                Text($"{ReportParts.Joined(", ", c.OffenseName, c.Statute, c.Level, dps ? c.DpsOffenseCode : null)} (counts: {c.Counts})")));
    }

    /// <summary>The name record's contact details, the descriptors its print leaves out, and its profile.</summary>
    private async Task NameAsync(Guid nameId, CancellationToken cancellationToken)
    {
        // As the name print rules (1.27): a victim with a pseudonym in force is not identified on any print, for anyone.
        if (await ScreenPseudonyms.ForNameAsync(db, currentUser, nameId, cancellationToken) is not null)
        {
            _blocks.Add(new ReportNote("This person's contact details and profile are withheld."));
            return;
        }
        var name = await sender.Send(new GetNameByIdQuery(nameId), cancellationToken);
        var profile = await sender.Send(new GetNameProfileQuery(nameId) { AsRecorded = true }, cancellationToken);
        if (name is null || profile is null)
        {
            _notIncluded.Add("The name's profile" + NotAvailable);
            return;
        }
        var label = await ReportParts.LabelsAsync(db, tenant, [name.EthnicityId, name.SkinToneId], cancellationToken);
        Add(
        [
            new("Ethnicity", label(name.EthnicityId)),
            new("Skin tone", label(name.SkinToneId)),
            new("Unidentified", name.IsUnidentified ? "Yes" : null),
            new("Fingerprint classification", name.FingerprintClassification),
            new("Modus operandi", name.ModusOperandi),
            new("Address", await AddressAsync(name.PrimaryLocationId)),
            new("Second address", await AddressAsync(name.SecondaryLocationId)),
            new("Phone", ReportParts.Joined(" ext. ", name.PrimaryPhone, name.PrimaryPhoneExtension)),
            new("Work phone", ReportParts.Joined(" ext. ", name.WorkPhone, name.WorkPhoneExtension)),
            new("Other phone", ReportParts.Joined(" ext. ", name.OtherPhone, name.OtherPhoneExtension)),
            new("Organization type", name.OrganizationType is { } type ? OrganizationTypes.Label(type) : null),
            new("Closed on", name.ClosedOn?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)),
        ]);

        static string Dates(DateTime? from, DateTime? to) => $"{ReportPrinter.Date(from)} to {ReportPrinter.Date(to)}".Trim() is var dates && dates == "to" ? "" : dates;
        Table(["Other name", "Type", "Dates"], profile.Aliases, a =>
            [ReportParts.Joined(", ", a.LastOrBusinessName, ReportParts.Joined(" ", a.FirstName, a.MiddleName)), a.AliasTypeLabel, Dates(a.FromDate, a.ToDate)]);
        Table(["Other date of birth"], profile.AdditionalDatesOfBirth, d => [ReportPrinter.Date(d.DateOfBirth)]);
        Table(["Identifier", "Number", "Issued by"], profile.Identifiers, i => [i.IdentifierTypeLabel ?? i.IdentifierTypeCode, i.Value, i.IssuingAuthority]);
        Table(["Scar, mark or tattoo", "Where", "Description"], profile.ScarsMarksTattoos, s => [s.TypeLabel, s.BodyLocationLabel, s.Description]);
        Table(["Address", "Type", "Dates"], profile.Addresses, a => [a.AddressText ?? "Not shown", a.AddressTypeLabel, Dates(a.FromDate, a.ToDate)]);
        Table(["Email"], profile.Emails, e => [e.Address]);
        Table(["Employer", "Occupation", "Dates"], profile.Employers, e => [e.EmployerName, e.Occupation, Dates(e.FromDate, e.ToDate)]);
        Table(["Described on", "Height", "Weight", "Hair", "Eyes", "Skin tone"], profile.DescriptorHistory, d =>
            [ReportPrinter.Date(d.EffectiveDate), ReportParts.Height(d.HeightInches), ReportParts.Weight(d.WeightLbs), d.HairColorLabel, d.EyeColorLabel, d.SkinToneLabel]);
        Table(["Organization", "Role", "Phone", "Dates"], profile.Organizations, o => [o.OrganizationName, o.RoleLabel, o.Phone, Dates(o.FromDate, o.ToDate)]);

        async Task<string?> AddressAsync(Guid? locationId) =>
            Place(locationId, await ReportParts.PlaceAsync(sender, p, locationId, cancellationToken), PseudonymSubstitution.Nothing);

        void Table<T>(IReadOnlyList<string> headers, IReadOnlyList<T> rows, Func<T, IReadOnlyList<string?>> cells)
        {
            if (rows.Count > 0)
                _blocks.Add(new ReportTable(headers, rows.Select(cells).ToList()));
        }
    }

    /// <summary>
    /// What a driver or an owner is called on the paper: by the pseudonym of a protected victim, by name, or as a deleted name
    /// record to someone who may not see one (1.3, D30). One the reader may not see at all makes the report incomplete.
    /// </summary>
    private async Task<Func<Guid?, string?>> PeopleAsync(
        IReadOnlyList<Guid?> nameIds, PseudonymSubstitution pseudonyms, CancellationToken cancellationToken)
    {
        var ids = nameIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return _ => null;
        var names = await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => ids.Contains(n.Id))
            .Select(n => new { n.Id, n.IsDeleted, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth })
            .ToDictionaryAsync(n => n.Id, cancellationToken);
        if (names.Count != ids.Count)
            _notIncluded.Add("Drivers and owners" + NotAvailable);
        var seeDeleted = db.Access.CanSeeDeletedNames;
        return nameId =>
        {
            if (nameId is not { } id)
                return null;
            if (!names.TryGetValue(id, out var n))
                return "Not shown";
            var called = n.NameType == NameTypes.Business ? n.LastOrBusinessName
                : ReportParts.Joined(", ", n.LastOrBusinessName, ReportParts.Joined(" ", n.FirstName, n.MiddleName))!;
            return pseudonyms.VictimNamed(id, called, n.DateOfBirth)?.NameCell ?? (n.IsDeleted && !seeDeleted ? "Deleted name record" : called);
        };
    }

    private static string? Place(Guid? locationId, PrintedPlace? place, PseudonymSubstitution pseudonyms) =>
        locationId is null ? null : pseudonyms.PlaceCell(locationId, place) ?? "Not shown";

    private static string? YesNo(bool? value) => value switch { true => "Yes", false => "No", _ => null };

    /// <summary>A block of the fields that say something; none when no field does.</summary>
    private void Add(IReadOnlyList<ReportField> fields)
    {
        var kept = fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();
        if (kept.Count > 0)
            _blocks.Add(new ReportFields(kept));
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

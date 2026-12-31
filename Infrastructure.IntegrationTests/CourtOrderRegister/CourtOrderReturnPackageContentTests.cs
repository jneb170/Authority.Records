using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Cases.Commands.AssessCaseSolvability;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What the return package (roadmap 1.20 PR 4, D14) holds of each record beyond its everyday report, so that nothing on a
/// record is gone from the paper as well once PR 4b removes it; and the package refused rather than short, in every way a
/// linked record or an audit row can fail it.
/// </summary>
public sealed class CourtOrderReturnPackageContentTests : CourtOrderCarryOutHarness
{
    private readonly AuditWriterSwitch _writer = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<IAuditWriter>(sp => _writer.Around(
            new ScopedAuditWriter(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<AuditDisplayNameCache>())));
    }

    private static string Text(IEnumerable<ReportSection> sections) =>
        JsonSerializer.Serialize(sections.Select(s => new { s.Title, Blocks = s.Blocks.Cast<object>() }),
            new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>The section that holds what a record's report leaves out, by the record's own title.</summary>
    private static string Rest(RecordReport report, string record) =>
        Text([Assert.Single(report.Sections, s => s.Code == RecordRemainderBuilder.Section && s.Title.StartsWith(record, StringComparison.Ordinal))]);

    private static void Holds(string text, params string[] values) => Assert.All(values, v => Assert.Contains(v, text));

    private async Task<Guid> ItemAsync(string type, string label)
    {
        await using var db = CreateDb();
        var item = new PicklistItem(JurisdictionId, AgencyA, type, label.ToUpperInvariant(), label, sortOrder: 1);
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task<Guid> VehicleAsync(string ownerType, Guid ownerId, Guid? driver = null, Guid? owner = null, string remarks = "Vehicleremark")
    {
        var vehicle = (await Send(new CreateVehicleCommand(
            new VehicleDetailsInput
            {
                VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
                StyleCode = "4D", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
            },
            new VehiclePlateInput("ABC1234", "TX", false, 2027, false, "PC", null, null, null, null)))).Id;
        Guid plate;
        await using (var db = CreateDb())
            plate = await db.Vehicles.Where(v => v.Id == vehicle).SelectMany(v => v.Plates).Select(x => x.Id).SingleAsync();
        await Send(new LinkVehicleInvolvementCommand(ownerType, ownerId, vehicle, await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null,
            new ReportVehicleFactsInput
            {
                PlateId = plate, DriverNameId = driver, OwnerNameId = owner, IsCommercial = true, CarriesHazardousMaterial = true,
                Damage = "Damagetext", Remarks = remarks,
            }));
        return vehicle;
    }

    /// <summary>Fills the arrest's own copy of the person arrested, every field of it.</summary>
    private async Task CopyPersonAsync(Record r)
    {
        DateTime arrestedAt;
        await using (var db = CreateDb())
            arrestedAt = await db.Arrests.Where(a => a.Id == r.ArrestId).Select(a => a.ArrestedAt).SingleAsync();
        await Send(Versioned(new SaveArrestPageCommand(r.ArrestId, r.NameId, arrestedAt, await ItemAsync(PicklistTypes.ArrestType, "Arresttypelabel"), "AR-26-CO1",
            AtTimeOfName: new NameSnapshotInput(NameTypes.Person, "Quillfeather", "Marlowe", "Ansel", await ItemAsync(PicklistTypes.Sex, "Sexlabel"),
                await ItemAsync(PicklistTypes.Race, "Racelabel"), new DateTime(1990, 4, 12), "DL5550001", await ItemAsync(PicklistTypes.State, "Statelabel"),
                71, 188, await ItemAsync(PicklistTypes.HairColor, "Hairlabel"), await ItemAsync(PicklistTypes.EyeColor, "Eyelabel"),
                await ItemAsync(PicklistTypes.Suffix, "Suffixlabel"), "Birthplace", "FBI5550002", "LOC5550003", "512-555-0101", "11", "512-555-0102", "12",
                "512-555-0103", "13", "123-45-6789", IsCitizen: true, null, new NameSnapshotAddressDto(null, null, "1 First Ln"),
                new NameSnapshotAddressDto(null, null, "2 Second Ln"), await ItemAsync(PicklistTypes.Ethnicity, "Ethnicitylabel")))));
    }

    [Fact]
    public async Task An_incident_is_printed_with_its_vehicles_and_all_it_says_of_its_people_and_property()
    {
        var r = await ArrestAsync();
        var driver = await CreateNameAsync("Driverson", "Dana", new DateTime(1970, 2, 3));
        var owner = await CreateNameAsync("Ownersen", "Olive", new DateTime(1971, 2, 3));
        await VehicleAsync(InvolvementOwnerTypes.Incident, r.IncidentId, driver, owner);
        var witness = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, driver,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await Send(new UpdateReportPersonCommand(witness, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness"), StatementTaken: true, null, null, "Red jacket"));
        var gun = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "13", IsIdentifiable = true, Make = "Makename", Model = "Modelname", SerialNumberState = PropertySerialStates.Known,
            SerialNumber = "SER123", OwnerAppliedNumber = "OAN77", Color = "Colorname", Description = "Itemdescription", Caliber = "9",
        }))).Id;
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, gun, await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null,
            new ReportPropertyFactsInput
            {
                Value = 450, ValueSourceId = await RoleAsync(PicklistTypes.PropertyValueSource, "Owner"), LocationId = await CreateLocationAsync("Recovery Rd"),
                OwnerNameId = owner, Remarks = "Propertyremark",
            }));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        var rest = Rest(report, "Incident ");
        Holds(rest, "2003", "Accord", "1HGCM82633A004352", "TX ABC1234 PC 2027", "Driverson, Dana", "Ownersen, Olive", "Damagetext", "Vehicleremark",
            "Hazardous material", "Statement taken", "Red jacket",
            "Makename Modelname", "SER123", "OAN77", "Colorname", "Itemdescription", "Caliber", "$450", "Value given by", "100 Recovery Rd", "Propertyremark");

        // A field added to what a report says of a person, a vehicle or an item is added to the package and to the list above
        // (each has one that only tells the screen a protected victim's vehicle is hidden, which the package prints as withheld; an item's VehicleWords only restate its make and color in words).
        Assert.Equal((22, 21, 47, 39, 5),
            (typeof(ReportPersonDto).GetProperties().Length, typeof(ReportPersonSnapshotDto).GetProperties().Length,
                typeof(ReportVehicleDto).GetProperties().Length, typeof(ReportPropertyDto).GetProperties().Length, typeof(ReportPropertyDrugLineDto).GetProperties().Length));
    }

    [Fact]
    public async Task An_arrest_is_printed_with_its_type_its_vehicle_and_its_whole_copy_of_the_person()
    {
        var r = await ArrestAsync();
        await VehicleAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        await CopyPersonAsync(r);
        var chargeId = await ChargeAsync();
        await using (var db = CreateDb())
        {
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.FromMotorVehicleStop, false));
            // Post-MVP item 5: what the arrest says of its charge, and the numbers that follow it to court.
            var line = new ArrestChargeLink(JurisdictionId, r.ArrestId, chargeId, UserA, 1, 7, new DateOnly(2026, 1, 9), false);
            db.Add(line);
            var numbers = new ArrestTracking(JurisdictionId, AgencyA, r.ArrestId);
            numbers.Set("BOOK118", "123456789X", "5123456", [line], [(line.Id, ["A001"])], StateProfile.FromConfigValue("TX").ArrestTracking, UserA);
            db.Add(numbers);
            PicklistItem Item(string type, string label) => new(JurisdictionId, AgencyA, type, label, label, 0, isSystemDefault: false);
            PicklistItem jail = Item(PicklistTypes.BookingFacility, "Jaillabel"), method = Item(PicklistTypes.CustodyReleaseMethod, "Releaselabel"),
                country = Item(PicklistTypes.Country, "Countrylabel");
            var custody = new ArrestCustody(JurisdictionId, AgencyA, r.ArrestId);
            var held = new DateTime(2026, 1, 11, 18, 0, 0, DateTimeKind.Utc);
            custody.Set(new ArrestCustodyEntry(ArrestCustodyAnswers.Jail, jail.Id, null, held.AddMinutes(1), held.AddMinutes(2), held.AddMinutes(3), "Magistratename",
                held.AddMinutes(4), held.AddMinutes(14), method.Id, true, true, country.Id, held.AddMinutes(6), held.AddMinutes(7)), held, held.AddDays(1), UserA);
            // What is asked of a juvenile under every answer (post-MVP item 6); what only a juvenile's answers ask is in JuvenileCustodyFlowTests.
            var office = Item(PicklistTypes.JuvenileProcessingOffice, "Officelabel");
            custody.Set(custody.Entry with
            {
                Juvenile = new(office.Id, held.AddMinutes(8), held.AddMinutes(9), "Parentname", JuvenileAdults.Custodian, held.AddMinutes(10), "Parentnote", held.AddMinutes(11),
                    held.AddMinutes(12), "Warnername", CaseHandling: JuvenileCaseHandlings.FirstOffender, CaseHandledAtUtc: held.AddMinutes(13)),
            }, held, held.AddDays(1), UserA, juvenile: true);
            // What a connected jail says of the arrest (1G.0 PR 13b).
            var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jailsystem", UserA, held);
            var state = CourtOrderExecutorHarness.HandedOver(connection, r.ArrestId);
            db.AddRange(jail, method, country, office, custody, connection, CourtOrderExecutorHarness.OutsideReference(state, "26-JAILSAYS"),
                InterfaceOutsideReference.Of(state, InterfaceReferenceKind.CustodyStatus, "released", held.AddMinutes(15), Guid.NewGuid(), held));
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var package = await Send(new PrintCourtOrderReturnPackageCommand(orderId));
        var rest = Rest(package, "Arrest AR-26-CO1");

        Holds(rest, "From a motor vehicle stop", "Arresttypelabel", "Quillfeather, Marlowe Ansel", "Sexlabel", "Racelabel", "Ethnicitylabel", "Hairlabel", "Eyelabel", "Suffixlabel", "***-**-6789",
            "Statelabel DL5550001", "FBI5550002", "LOC5550003", "1 First Ln", "2 Second Ln", "512-555-0101 ext. 11", "512-555-0102 ext. 12", "512-555-0103 ext. 13",
            "1HGCM82633A004352", "Vehicleremark");
        Assert.DoesNotContain("123-45-6789", rest);
        // StopDataMissing and TrackingMissing are worked out for the agency's officers and are nothing the arrest holds. Its areas (roadmap 1.12) are
        // worked out by the agency's map from its address and day, which are printed.
        Assert.Equal(37, typeof(ArrestDto).GetProperties().Length);
        // The rest of the charge line and the numbers are in the arrest's own report, before this section.
        Holds(rest, "family violence", "Jailsystem: booking number", "26-JAILSAYS, since", "Jailsystem: custody status", "Released, since 01/11/2026 12:15 CST");
        Holds(Text(package.Sections), "BOOK118", "123456789X", "05123456", "A001", "01/09/2026");
        // The whole custody record too: a field added to it is added to the arrest's report and to this list.
        Holds(Text(package.Sections), "Taken to jail", "Jaillabel", "01/11/2026 12:01 CST", "01/11/2026 12:02 CST", "01/11/2026 12:03 CST", "Magistratename",
            "01/11/2026 12:04 CST", "01/11/2026 12:14 CST", "Releaselabel", "Written", "Countrylabel", "01/11/2026 12:06 CST", "01/11/2026 12:07 CST");
        Holds(Text(package.Sections), "Officelabel", "01/11/2026 12:08 CST", "01/11/2026 12:09 CST", "Parentname", "Adult they live with", "01/11/2026 12:10 CST", "Parentnote",
            "01/11/2026 12:11 CST", "01/11/2026 12:12 CST", "Warnername", "First offender program", "01/11/2026 12:13 CST");
        Assert.Equal((16, 16), (Own(typeof(ArrestCustodyEntry)), Own(typeof(JuvenileCustodyEntry))));
        static int Own(Type entry) => entry.GetProperties().Count(p => p.GetMethod?.IsStatic == false);
        Assert.Equal((5, 9), (typeof(ArrestChargeLineDto).GetProperties().Length, typeof(Modules.Records.Application.Arrests.Tracking.ArrestTrackingDto).GetProperties().Length));
    }

    [Fact]
    public async Task A_name_record_is_printed_with_its_contact_details_and_its_profile()
    {
        var r = await ArrestAsync();
        var home = await CreateLocationAsync("Home Ln");
        await Send(Versioned(new UpdateNameDetailsCommand(r.NameId, NameTypes.Person, "Quillfeather", "Marlowe", null, null, null, new DateTime(1990, 4, 12), null, null,
            null, null, null, null, null, null, null, null, null, false, null, PrimaryLocationId: home, PrimaryPhone: "512-555-0101", WorkPhone: "512-555-0102",
            OtherPhone: "512-555-0103", EthnicityId: await ItemAsync(PicklistTypes.Ethnicity, "Ethnicitylabel"),
            FingerprintClassification: "Fingerclass", ModusOperandi: "Modustext")));
        await Send(new SaveNameAliasCommand(r.NameId, null, null, "Aliaslast", "Aliasfirst", null));
        await Send(new SaveNameAdditionalDateOfBirthCommand(r.NameId, null, new DateTime(1991, 5, 13)));
        await Send(new SaveNameIdentifierCommand(r.NameId, null, await RoleAsync(PicklistTypes.NameIdentifierType, "PP"), "PASS5551", "Issuername"));
        await Send(new SaveNameEmailCommand(r.NameId, null, "subject@example.test"));
        await Send(new SaveNameEmployerCommand(r.NameId, null, "Employername", null, "Occupationtext", null, null));
        await Send(new SaveNameAddressCommand(r.NameId, null, await CreateLocationAsync("Former Ln"), null, null, null));
        await Send(new SaveNameScarMarkTattooCommand(r.NameId, null, null, null, "Tattootext"));
        await Send(new RecordNameDescriptorsCommand(r.NameId, new DateTime(2024, 3, 2), 70, 181, null, null, null));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, r.NameId));

        var rest = Rest(await Send(new PrintCourtOrderReturnPackageCommand(orderId)), "Name ");

        Holds(rest, "Ethnicitylabel", "FINGERCLASS", "Modustext", "100 Home Ln", "512-555-0101", "512-555-0102", "512-555-0103", "Aliaslast, Aliasfirst", "05/13/1991",
            "PASS5551", "Issuername", "subject@example.test", "Employername", "Occupationtext", "Former Ln", "Tattootext", "181 lb");
        Assert.Equal((52, 10), (typeof(NameDto).GetProperties().Length, typeof(NameProfileDto).GetProperties().Length));
    }

    [Fact]
    public async Task A_case_is_printed_with_each_filings_charges_checklist_and_disclosures()
    {
        var r = await ArrestAsync();
        await Send(new Modules.Records.Application.Narratives.Commands.CreateNarrative.CreateNarrativeCommand(
            NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        await AddFileAsync(AttachmentOwnerTypes.Case, caseId);
        await Send(new AssessCaseSolvabilityCommand(caseId, [SolvabilityFactors.WitnessExists]));
        await Send(new AssessCaseSolvabilityCommand(caseId, [SolvabilityFactors.SuspectNamed]));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));
        var rest = Rest(report, "Case ");

        Holds(rest, "Filing 1", "CR-26-0413", "AR-26-CO1", "BURGLARY OF BUILDING", "30.02(c)(1)", "(counts: 1)", "Disclosures", "1 items", SolvabilityFactors.Label(SolvabilityFactors.WitnessExists));
        Assert.Contains("(1 of them the incident's)", Text([report.Sections[0]]));
        // Of a filing, all but the two that say how a screen names a protected defendant (roadmap 1.27): the package is as recorded; and the three
        // that tell its officer, before they certify, how much it would send now, and what of it and of the defendant's arrests not (1.8, D26), which
        // are those records' and not the filing's.
        Assert.Equal((44, 14, 21, 15), (typeof(CaseFilingDto).GetProperties().Length, typeof(CaseDetailDto).GetProperties().Length,
            typeof(CaseTaskDto).GetProperties().Length, typeof(CaseActivityDto).GetProperties().Length));
    }

    [Theory]
    [InlineData("State v. Pseudovictim", "State v. [A.B.]", "Quillfeather", "Marlowe")]
    [InlineData("CR26PSEUDOVICTIM", PseudonymText.Withheld, "Quillfeather", "Marlowe")]
    // Of a defendant with the victim's surname, whom the case is called after.
    [InlineData("State v. Pseudovictim", "State v. Pseudovictim", "Pseudovictim", "Marlowe")]
    [InlineData("In re Alma Pseudovictim", "In re [A.B.]", "Pseudovictim", "Marlowe")]
    // One with the victim's first name too, which a case is not called after.
    [InlineData("State v. Pseudovictim (Alma)", "State v. Pseudovictim ([Withheld])", "Pseudovictim", "Marlowe Alma")]
    // Of the victim, who was arrested too.
    [InlineData("State v. Pseudovictim", "State v. [A.B.]", "Pseudovictim", "Alma")]
    public async Task A_filings_case_number_that_names_a_protected_victim_is_printed_as_the_filings_notes_are(string number, string printed, string last, string first)
    {
        var r = await ArrestAsync(last: last, first: first);
        var victim = first == "Alma" ? r.NameId : await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new Modules.Records.Application.Narratives.Commands.CreateNarrative.CreateNarrativeCommand(
            NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await using (var db = CreateDb())
            await db.CaseFilings.Where(f => f.CaseId == caseId).ExecuteUpdateAsync(s => s.SetProperty(f => f.ProsecutorCaseNumber, number));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        var rest = Rest(await Send(new PrintCourtOrderReturnPackageCommand(orderId)), "Case ");

        Holds(rest, "Filing 1", printed);
        Assert.DoesNotContain("Alma", rest, StringComparison.OrdinalIgnoreCase);
        if (!printed.Contains("Pseudovictim", StringComparison.Ordinal))
            Assert.DoesNotContain("Pseudovictim", rest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_case_alone_whose_filing_names_an_arrest_the_clerk_cannot_see_is_refused()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await Send(new Modules.Records.Application.Narratives.Commands.CreateNarrative.CreateNarrativeCommand(
            NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        await FileAsync(caseId, r.NameId, r.ArrestId);
        var orderId = await ConfirmedAsync((CourtOrders.CaseRecord, caseId));
        await Send(new RestrictRecordCommand(CourtOrders.ArrestRecord, r.ArrestId, nameof(RecordRestrictions.Internal), "Internal inquiry."));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedInternal])));
        Assert.Equal("court-order.scope.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Code);
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        Assert.Contains("AR-26-CO1", Rest(await Send(new PrintCourtOrderReturnPackageCommand(orderId)), "Case "));
    }

    [Fact]
    public async Task An_issued_citation_that_lacks_a_legal_element_is_said_to_and_every_field_of_one_is_known()
    {
        var r = await ArrestAsync();
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citationId).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsIssued, true).SetProperty(c => c.FromMotorVehicleStop, true));
        await using (var db = CreateDb())
            await db.CitationReadModels.Where(c => c.Id == citationId).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsIssued, true));
        var orderId = await ConfirmedAsync((CourtOrders.CitationRecord, citationId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        Assert.Contains("Issued without something the law requires of a citation", Text([report.Sections[0]]));
        Holds(Rest(report, "Citation CT-26-CO1"), "From a motor vehicle stop");
        // StopDataMissing is worked out for the agency's officers and is nothing the citation holds; its areas are worked out from what is printed.
        Assert.Equal((35, 6, 9, 2, 17), (typeof(CitationDto).GetProperties().Length, typeof(CitationOfficerProfileDto).GetProperties().Length,
            typeof(CitationVehicleDto).GetProperties().Length, typeof(CitationTexasDetailsDto).GetProperties().Length,
            typeof(CitationOffenseDetailsDto).GetProperties().Length));
    }

    [Fact]
    public async Task A_protected_victim_who_was_arrested_and_cited_is_identified_nowhere_in_the_package()
    {
        var r = await ArrestAsync();
        await CopyPersonAsync(r);
        var home = await CreateLocationAsync("Home Ln");
        var housemate = await CreateNameAsync("Housemate", "Hal", new DateTime(1975, 4, 12));
        foreach (var (id, last, first, born) in new[] { (r.NameId, "Quillfeather", "Marlowe", 1990), (housemate, "Housemate", "Hal", 1975) })
            await Send(Versioned(new UpdateNameDetailsCommand(id, NameTypes.Person, last, first, null, null, null, new DateTime(born, 4, 12), null, null,
                null, null, null, null, null, null, null, null, null, false, null, PrimaryLocationId: home, PrimaryPhone: "512-555-0177")));
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        var victim = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, housemate, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await Send(new RecordVictimPseudonymCommand(victim, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await using (var db = CreateDb())
        {
            // The jail's booking number leads to them as the agency's own does (1G.0 PR 13b).
            var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jailsystem", UserA, DateTime.UtcNow);
            var state = CourtOrderExecutorHarness.HandedOver(connection, r.ArrestId);
            db.AddRange(connection, CourtOrderExecutorHarness.OutsideReference(state, "26-JAILSAYS"),
                InterfaceOutsideReference.Of(state, InterfaceReferenceKind.CustodyStatus, "released", DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citationId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        // The housemate is on the paper, without the address and the phone they share with the victim.
        Holds(Rest(report, "Incident "), "Housemate", PseudonymSubstitution.WithheldCell);
        var records = Text(report.Sections.Skip(1));
        Assert.Contains("A.B.", records);
        Holds(records, "Jailsystem: booking number", "Jailsystem: custody status", "Released, since");
        Assert.All(["Quillfeather", "Marlowe", "Ansel", "DL5550001", "FBI5550002", "LOC5550003", "First Ln", "Second Ln", "Home Ln", "512-555", "6789", "04/12/1990", "JAILSAYS"],
            t => Assert.DoesNotContain(t, records));
    }

    [Fact]
    public async Task The_name_of_a_place_is_printed_as_recorded_whoever_prints_it()
    {
        // The owner of the record once lived in the home of a victim protected on another report. What a court is sent is no screen
        // (roadmap 1.12): were it, a clerk who may not see her name would hand out a package that is not whole, and not know it.
        var r = await ArrestAsync();
        var home = await CreateLocationAsync("Former Ln");
        await using (var db = CreateDb())
            await db.LocationReadModels.Where(l => l.Id == home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Kind, LocationKinds.NamedPlace).SetProperty(l => l.CommonPlaceName, "Pseudovictim residence"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        foreach (var nameId in new[] { victim, r.NameId })
            await Send(new SaveNameAddressCommand(nameId, null, home, null, null, null));
        var report = await CreateIncidentAsync(number: "26-COP");
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, r.NameId));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        Assert.DoesNotContain("Pseudovictim", Assert.Single((await Send(new GetNameProfileQuery(r.NameId)))!.Addresses).AddressText);
        Holds(Rest(await Send(new PrintCourtOrderReturnPackageCommand(orderId)), "Name "), "Pseudovictim residence", "Former Ln");
    }

    [Fact]
    public async Task A_protected_victim_who_drove_the_vehicle_is_named_only_by_the_pseudonym()
    {
        var r = await ArrestAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await VehicleAsync(InvolvementOwnerTypes.Incident, r.IncidentId, victim, victim, "Pseudovictim was asleep in the back.");
        // A citation on that report, for the same plate.
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        await using (var db = CreateDb())
        {
            db.CitationVehicles.Add(new CitationVehicle(JurisdictionId, AgencyA, citationId, "ABC 1234", null, null, 2003, "HOND", "4D", "SIL", false, false));
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CitationRecord, citationId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        // The vehicle is described, without the numbers that would say whose it is (the owner's ruling of 23 December 2026, 1.17).
        Holds(Rest(report, "Incident "), "A.B. (pseudonym)", "was asleep in the back.", "Accord", PseudonymSubstitution.WithheldCell);
        Assert.All(["Pseudovictim", "ABC1234", "ABC 1234", "1HGCM82633A004352"], told => Assert.DoesNotContain(told, Text(report.Sections)));

        // The name record itself: its profile is withheld, as its print withholds the name.
        var name = await Send(new PrintCourtOrderReturnPackageCommand(await ConfirmedAsync((CourtOrders.NameRecord, victim))));
        Assert.Contains("profile are withheld", Text(name.Sections));
        Assert.DoesNotContain("Pseudovictim", Text(name.Sections));
    }

    /// <summary>A second record of the victim that nobody merged, which the report lists too and which was corrected in the name index since.</summary>
    [Fact]
    public async Task A_duplicate_of_a_protected_victim_who_drove_the_vehicle_is_named_only_by_the_pseudonym()
    {
        var r = await ArrestAsync();
        var born = new DateTime(1980, 6, 1);
        var (victim, duplicate) = (await CreateNameAsync("Pseudovictim", "Alma", born), await CreateNameAsync("Pseudovictim", "Alma", born));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await VehicleAsync(InvolvementOwnerTypes.Incident, r.IncidentId, duplicate, duplicate);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Names.Where(n => n.Id == duplicate).ExecuteUpdateAsync(s => s.SetProperty(n => n.LastOrBusinessName, "Marsh")));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId))));

        Holds(Rest(report, "Incident "), "A.B. (pseudonym)", "Accord", PseudonymSubstitution.WithheldCell);
        Assert.All(["Pseudovictim", "Marsh", "ABC1234", "1HGCM82633A004352"], told => Assert.DoesNotContain(told, Text(report.Sections)));
    }

    [Fact]
    public async Task A_package_whose_audit_rows_cannot_be_written_is_refused_and_no_output_is_handed_out()
    {
        var r = await ArrestAsync("AR-26-JUV", "Quillfeather", "Marlowe", DateTime.UtcNow.Date.AddYears(-14));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var adult = await ArrestAsync("AR-26-CO2", "Bystander", "Bea", new DateTime(1960, 1, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, adult.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await AddFileAsync(AttachmentOwnerTypes.Incident, adult.IncidentId);
        var restricted = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var protecting = await ConfirmedAsync((CourtOrders.IncidentRecord, adult.IncidentId));

        // Only the record's own rows fail: the order's would refuse the print by itself.
        _writer.Fails = e => e.EventType == IRestrictedRecordAccessLog.Opened;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Send(new PrintCourtOrderReturnPackageCommand(restricted)));
        _writer.Fails = e => e.EventType == nameof(PrintIncidentReportCommand);
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Send(new PrintCourtOrderReturnPackageCommand(protecting)));
        await using (var db = CreateDb())
            Assert.DoesNotContain(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync(), o => o.Outcome == RecordOutputs.Completed);

        _writer.Fails = _ => false;
        await Send(new PrintCourtOrderReturnPackageCommand(restricted));
        await Send(new PrintCourtOrderReturnPackageCommand(protecting));
    }

    [Fact]
    public async Task Each_restricted_record_in_a_package_is_on_its_own_trail_as_opened()
    {
        var r = await ArrestAsync("AR-26-JUV", "Quillfeather", "Marlowe", DateTime.UtcNow.Date.AddYears(-14));
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        await OpenCaseAsync(r.IncidentId);
        foreach (var (type, id) in new[] { (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CitationRecord, citationId) })
            await Send(new RestrictRecordCommand(type, id, nameof(RecordRestrictions.Internal), "Internal inquiry."));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CitationRecord, citationId));
        DateTime before;
        await using (var db = CreateDb())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);

        await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        await using var read = CreateDb();
        var opened = await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.EventType == IRestrictedRecordAccessLog.Opened && a.OccurredOnUtc > before).Select(a => a.RequestName!).ToListAsync();
        Assert.Equal(new[] { CourtOrders.CaseRecord, CourtOrders.CitationRecord, CourtOrders.IncidentRecord }
            .Select(t => PrintCourtOrderReturnPackageHandler.OpenedAs(t).RequestName).Order(StringComparer.Ordinal), opened.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(CourtOrders.IncidentRecord, CourtOrders.ArrestRecord)]
    [InlineData(CourtOrders.IncidentRecord, CourtOrders.CitationRecord)]
    [InlineData(CourtOrders.ArrestRecord, CourtOrders.IncidentRecord)]
    [InlineData(CourtOrders.CitationRecord, CourtOrders.IncidentRecord)]
    public async Task A_linked_record_the_clerk_cannot_see_refuses_the_package_whichever_way_the_link_runs(string printed, string hidden)
    {
        var r = await ArrestAsync();
        var ids = new Dictionary<string, Guid>
        {
            [CourtOrders.ArrestRecord] = r.ArrestId, [CourtOrders.IncidentRecord] = r.IncidentId,
            [CourtOrders.CitationRecord] = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber),
        };
        var orderId = await ConfirmedAsync((printed, ids[printed]));
        await Send(new RestrictRecordCommand(hidden, ids[hidden], nameof(RecordRestrictions.Internal), "Internal inquiry."));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedInternal])));
        Assert.Equal("court-order.scope.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Code);
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await Send(new PrintCourtOrderReturnPackageCommand(orderId));
    }

    /// <summary>Roadmap 1.12: the court gets the whole record, so a place is named as recorded, even after somebody whom another report protects and whoever prints it.</summary>
    [Fact]
    public async Task A_place_called_after_somebody_protected_on_another_report_is_printed_as_recorded()
    {
        var r = await ArrestAsync();
        var home = new LocationFactory().Create(JurisdictionId, new LocationContent
        {
            Kind = LocationKinds.Address, StreetNumber = "4512", StreetAddress = "Harborview", City = "Plano", PlaceNames = ["Zephyrine residence"],
            Address = "Zephyrine residence, 4512 Harborview, Plano",
        });
        var farm = new LocationFactory().Create(JurisdictionId, new LocationContent { Kind = LocationKinds.NamedPlace, City = "Allen", PlaceNames = ["Zephyrine farm"] });
        var victim = await CreateNameAsync("Zephyrine", "Alma", new DateTime(1985, 6, 1));
        await using (var db = CreateDb())
        {
            db.Locations.AddRange(home, farm);
            await db.SaveChangesAsync();
            await db.Names.Where(n => n.Id == victim || n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, home.Id));
            await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(s => s.SetProperty(n => n.SecondaryLocationId, farm.Id));
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, farm.Id));
            await db.ArrestReadModels.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, farm.Id));
            await db.ArrestNameSnapshots.Where(a => a.ArrestId == r.ArrestId).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.PrimaryLocationId, home.Id).SetProperty(a => a.PrimaryLocationAddress, home.Address));
        }
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var citation = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        ActWith(Clerk.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());

        var package = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        string Of(string title) => Text(package.Sections.Where(s => s.Title.StartsWith(title, StringComparison.Ordinal)));
        Holds(Of("Arrest AR-26-CO1"), "Zephyrine farm, Allen", "Zephyrine residence, 4512 Harborview, Plano");
        Holds(Of("Citation CT-26-CO1"), "Zephyrine residence, 4512 Harborview, Plano");
    }

    [Fact]
    public async Task Two_parts_of_a_long_package_hold_every_record_once_and_are_outputs_of_their_own()
    {
        const int all = PrintCourtOrderReturnPackageHandler.MaxRecords + 1;
        var nameId = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var incidentId = await CreateIncidentAsync();
        long incident;
        await using (var db = CreateDb())
            incident = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        for (var n = 1; n <= all; n++)
            await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-30).AddMinutes(n), [incident], $"AR-26-{n:000}"));
        List<Guid> arrests;
        await using (var db = CreateDb())
            arrests = await db.Arrests.Where(a => a.NameId == nameId).Select(a => a.Id).ToListAsync();
        var orderId = await ConfirmedAsync([.. arrests.Select(id => (CourtOrders.ArrestRecord, id))]);

        var first = await Send(new PrintCourtOrderReturnPackageCommand(orderId));
        var second = await Send(new PrintCourtOrderReturnPackageCommand(orderId, 2));

        static List<string?[]> Rows(RecordReport report) =>
            [.. Assert.IsType<ReportTable>(Assert.Single(report.Sections[0].Blocks, b => b is ReportTable)).Rows.Select(x => new[] { x[0], x[1] })];
        Assert.Equal((all - 1, 1), (Rows(first).Count, Rows(second).Count));
        Assert.Equal($"{all}", Rows(second)[0][0]);
        Assert.Equal(Enumerable.Range(1, all).Select(n => $"Arrest AR-26-{n:000}"),
            Rows(first).Concat(Rows(second)).Select(x => x[1]).Order(StringComparer.Ordinal));
        Assert.NotEqual(first.Header.OutputNumber, second.Header.OutputNumber);
        Assert.Contains(second.Sections[0].Blocks, b => b is ReportNote { Text: "Part 2 of 2: records 51 to 51 of the 51 this order removes." });
    }
}

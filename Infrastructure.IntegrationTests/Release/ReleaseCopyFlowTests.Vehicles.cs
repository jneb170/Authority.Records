using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// The plates and VINs of the vehicles on a report, withheld from a release copy's free text without the clerk (Gov't Code 552.130; the
/// owner's ruling of 24 December 2026): wherever the report or a linked record has the vehicle, whatever the preparer can read, and by
/// every number the vehicle has had. What describes it stays.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    private const string Plate = "QXZ4821";

    /// <summary>A VIN of before 1981, which has no check digit: only what is recorded can find it.</summary>
    private const string OldVin = "136370K123456";

    private async Task<Guid> OldCarAsync(string? plate = Plate) => (await Send(new CreateVehicleCommand(
        new()
        {
            VinState = VehicleVinStates.Known, Vin = OldVin, ModelYear = 1970, MakeCode = "CHEV", Model = "Chevelle", PrimaryColorCode = "RED",
            VehicleTypeCode = VehicleTypes.Automobile,
        },
        plate is null ? null : PlateOf(plate), VinOverrideReason: "A 1970 car"))).Id;

    private static VehiclePlateInput PlateOf(string number) => new(number, "TX", false, 2027, false, "PC", null, null, null, null);

    private async Task<Guid> OnReportAsync(string type, Guid record, Guid vehicle) =>
        await Send(new LinkVehicleInvolvementCommand(type, record, vehicle, await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null));

    /// <summary>Lists the car as stolen on the report, by its record; or, as before items named one, with its VIN as the serial number.</summary>
    /// <returns>The property item.</returns>
    private async Task<Guid> ListStolenAsync(Guid incidentId, Guid? vehicle, string serial = OldVin)
    {
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "03", IsIdentifiable = true, VehicleId = vehicle, SerialNumberState = PropertySerialStates.Unknown,
        }))).Id;
        if (vehicle is null)
        {
            await using var db = CreateDb();
            await db.PropertyItems.Where(p => p.Id == item).ExecuteUpdateAsync(u => u
                .SetProperty(p => p.SerialNumberState, PropertySerialStates.Known).SetProperty(p => p.SerialNumber, serial));
        }
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossStolen), null, new ReportPropertyFactsInput { Value = 9000 }));
        return item;
    }

    /// <summary>A citation on the report, with this plate on it, and tied to the vehicle record when one is given.</summary>
    private async Task CiteAsync(Guid incidentId, string plate, Guid? vehicle = null)
    {
        var defendant = await CreateNameAsync("Driverson", "Pat", Adult);
        await using var db = CreateDb();
        var issued = DateTime.UtcNow.Date.AddDays(-3);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", issued, "CT-26-REL3");
        citation.UpdateDetails("Speeding", issued, null, "CT-26-REL3", defendant, new UserModificationContext(UserA));
        db.Citations.Add(citation);
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
        await db.SaveChangesAsync();
        var cited = new CitationVehicle(JurisdictionId, AgencyA, citation.Id, plate, null, null, null, null, null, null, false, false);
        db.CitationVehicles.Add(cited);
        if (vehicle is { } id)
            db.CitationVehicleLinks.Add(CitationVehicleLink.ByUser(JurisdictionId, AgencyA, citation.Id, CitationVehicleValues.From(cited), id, UserA));
        await db.SaveChangesAsync();
    }

    /// <summary>A stop linked to the report, with one vehicle on it.</summary>
    private async Task StopAsync(Guid incidentId, FieldContactVehicleEntry vehicle)
    {
        var contact = await Send(new CreateFieldContactCommand(new FieldContactEntry
        {
            Kind = FieldContactKind.Consensual, ReasonId = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id,
            ContactedAt = DateTimeOffset.UtcNow.AddDays(-5), LocationId = await CreateLocationAsync("Marigold Ct", "Austin"),
            Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket", EstimatedAgeLow = 30, EstimatedAgeHigh = 40 }],
            Vehicles = [vehicle],
        }));
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        await Send(new LinkFieldContactCommand(contact.Id, InvolvementOwnerTypes.Incident, incidentId));
    }

    /// <summary>What a new copy of the report withholds of a narrative that says <paramref name="text"/>, each part with its reason.</summary>
    private async Task<IReadOnlyList<string>> WithheldOfAsync(Report report, string text, string reason = ReleaseReasons.TexasMotorVehicle)
    {
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", text));
        var narrative = (await WorkbenchAsync(await CopyAsync(report))).Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        Assert.All(narrative.MandatorySpans, s => Assert.Equal(reason, s.ReasonCode));
        return narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)).ToList();
    }

    [Theory]
    [InlineData("on the report")]
    [InlineData("taken off the report")]
    [InlineData("taken off the report, and deleted")]
    [InlineData("stolen, by its record")]
    [InlineData("on a linked arrest")]
    [InlineData("on a linked citation")]
    [InlineData("on a linked field contact")]
    public async Task The_plate_and_vin_of_a_vehicle_are_withheld_from_free_text_wherever_the_report_has_it(string where)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var car = await OldCarAsync();
        switch (where)
        {
            case "on the report":
                await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, car);
                break;
            case "taken off the report" or "taken off the report, and deleted":
                await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Vehicle, await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, car)));
                if (where.EndsWith("deleted", StringComparison.Ordinal))
                    await Send(new SoftDeleteVehicleCommand(car));
                break;
            case "stolen, by its record":
                await ListStolenAsync(report.IncidentId, car);
                break;
            case "on a linked arrest":
                await OnReportAsync(InvolvementOwnerTypes.Arrest, await ArrestAsync(report, Adult, "AR-26-REL8"), car);
                break;
            case "on a linked citation":
                // The citation has another plate than the record: both are the car's.
                await CiteAsync(report.IncidentId, "CTD9001", car);
                break;
            default:
                await StopAsync(report.IncidentId, new() { VehicleId = car });
                break;
        }

        // Read to decide: the preparer sees no vehicle, arrest, citation or contact.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.VehicleRead, Permissions.CitationRead, Permissions.FieldContactRead])));
        Assert.Equal(["QXZ-4821", "136370 K 123456"],
            await WithheldOfAsync(report, "A red 1970 Chevrolet Chevelle, TX plate QXZ-4821, VIN 136370 K 123456, was behind a car with plate RTY5566."));
    }

    [Fact]
    public async Task A_plate_known_only_from_a_citation_or_a_contact_and_a_vin_known_only_as_a_serial_number_are_withheld()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await ListStolenAsync(report.IncidentId, vehicle: null);
        await CiteAsync(report.IncidentId, "CTD-9001");
        await StopAsync(report.IncidentId, new() { PlateNumber = "STP7744", PlateStateCode = "TX" });

        Assert.Equal(["ctd9001", "STP 7744", OldVin], await WithheldOfAsync(report, $"Plates ctd9001 and STP 7744; the stolen car's VIN is {OldVin}."));
    }

    /// <summary>The report's copy of an item and the item can differ: a serial number either of them has is withheld.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stolen_cars_serial_number_is_withheld_from_the_item_or_from_the_reports_copy_alone(bool fromTheItem)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var item = await ListStolenAsync(report.IncidentId, vehicle: null);
        await using (var db = CreateDb())
        {
            if (fromTheItem)
                db.Entry((await db.PropertyInvolvements.SingleAsync(i => i.PropertyItemId == item)).Snapshot!)
                    .Property(nameof(ReportPropertySnapshot.SerialNumber)).CurrentValue = null;
            else
                db.Entry(await db.PropertyItems.SingleAsync(p => p.Id == item)).Property(nameof(PropertyItem.SerialNumber)).CurrentValue = null;
            await db.SaveChangesAsync();
        }

        Assert.Equal([OldVin], await WithheldOfAsync(report, $"The VIN is {OldVin}."));
    }

    [Fact]
    public async Task A_vin_that_only_a_contact_still_has_is_withheld()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var car = await OldCarAsync();
        await StopAsync(report.IncidentId, new() { VehicleId = car });
        await using (var db = CreateDb())
        {
            // The record was corrected since: the contact keeps what it copied.
            db.Entry(await db.Vehicles.SingleAsync(v => v.Id == car)).Property(nameof(Vehicle.Vin)).CurrentValue = "136370K999999";
            await db.SaveChangesAsync();
        }

        Assert.Equal([OldVin, "136370K999999"], await WithheldOfAsync(report, $"The VIN is {OldVin}, not 136370K999999."));
    }

    [Fact]
    public async Task What_was_typed_for_a_vin_nobody_could_read_withholds_no_word()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await ListStolenAsync(report.IncidentId, vehicle: null, serial: "UNKNOWN");

        Assert.Empty(await WithheldOfAsync(report, "OWNER UNKNOWN. The registration is unknown."));
    }

    [Fact]
    public async Task A_vin_that_another_contact_of_the_vehicle_still_has_is_withheld()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var other = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var car = await OldCarAsync();
        await StopAsync(other.IncidentId, new() { VehicleId = car });
        await using (var db = CreateDb())
        {
            db.Entry(await db.Vehicles.SingleAsync(v => v.Id == car)).Property(nameof(Vehicle.Vin)).CurrentValue = "136370K999999";
            await db.SaveChangesAsync();
        }
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, car);

        Assert.Equal([OldVin], await WithheldOfAsync(report, $"The VIN is {OldVin}."));
    }

    /// <summary>A mark on the text would tell the preparer what another agency's report saw on a vehicle they share.</summary>
    [Fact]
    public async Task A_plate_only_another_agencys_report_has_for_the_vehicle_is_not_marked()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var car = await OldCarAsync();
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, car);
        ActAs(UserB, AgencyB);
        var theirs = await OnReportAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), car);
        await using (var db = CreateDb())
        {
            db.Entry((await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(i => i.Id == theirs)).Snapshot!)
                .Property(nameof(ReportVehicleSnapshot.PlateNumber)).CurrentValue = "ZZB7001";
            await db.SaveChangesAsync();
        }
        ActAs(UserA, AgencyA);

        Assert.Equal([Plate], await WithheldOfAsync(report, $"Plate {Plate}, once ZZB7001."));
    }

    /// <summary>A plate taken off a vehicle as an error is its recording agency's only (1.9 D20): a mark would confirm it to another.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_plate_taken_off_a_vehicle_is_marked_for_the_agency_that_recorded_it_alone(bool ours)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var car = await OldCarAsync();
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, car);
        if (!ours)
            ActAs(UserB, AgencyB);
        await Send(new AcquireVehicleLockCommand(car));
        var plate = await Send(new RecordVehiclePlateCommand(car, PlateOf("ZZB7001")));
        await Send(new RemoveVehiclePlateCommand(car, plate.PlateId));
        await Send(new ReleaseVehicleLockCommand(car));
        ActAs(UserA, AgencyA);

        Assert.Equal(ours ? [Plate, "ZZB7001"] : [Plate], await WithheldOfAsync(report, $"Plate {Plate}, once ZZB7001."));
    }

    /// <summary>Somebody who lives in their car: the model year reads as a house number, and the address as a plain street's.</summary>
    [Theory]
    [InlineData("2003 Honda QXZ4821, Austin, TX 78701", true)]
    [InlineData("2003 Honda Accord, Austin, TX 78701", false)]
    public async Task An_address_that_reads_as_a_street_is_text_when_it_has_a_plate_in_it(string address, bool withPlate)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "Witness"));
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, await OldCarAsync());
        await using (var db = CreateDb())
        {
            db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[0])).Snapshot!)
                .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = address;
            await db.SaveChangesAsync();
        }

        var element = Element(await WorkbenchAsync(await CopyAsync(report)), $"person.{report.People[0]}.contact");

        Assert.Equal(withPlate, element.IsFreeText);
        Assert.Equal(withPlate ? [Plate] : [], element.MandatorySpans.Select(s => element.Value!.Substring(s.Start, s.Length)));
    }

    [Theory]
    [InlineData(ReleaseCopies.Report)]
    [InlineData(ReleaseCopies.BasicInformation)]
    public async Task A_location_with_a_plate_in_its_street_is_text_nobody_included_yet(string kind)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "Witness"));
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, await OldCarAsync());
        await SetIncidentLocationAsync(report.IncidentId, await CreateLocationAsync($"Marigold Ct {Plate}", "Austin"));

        var element = Element(await WorkbenchAsync(await CopyAsync(report, kind)), "incident.location");

        Assert.True(element.IsFreeText);
        Assert.Null(element.Decision);
        Assert.Equal([Plate], element.MandatorySpans.Select(s => element.Value!.Substring(s.Start, s.Length)));
    }

    [Fact]
    public async Task Each_plate_a_vehicle_has_had_is_withheld_and_a_word_that_is_a_plate_only_where_it_is_one()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var car = await OldCarAsync();
        await Send(new AcquireVehicleLockCommand(car));
        await Send(new RecordVehiclePlateCommand(car, PlateOf("HOPE")));
        await Send(new ReleaseVehicleLockCommand(car));
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, car);
        // What is typed when there was no plate is nobody's.
        await CiteAsync(report.IncidentId, "NONE");

        Assert.Equal(["QXZ4821", "HOPE", "Hope"], await WithheldOfAsync(report,
            "It had QXZ4821 last year, and HOPE now. I hope none is missing. None was: license plate Hope was found."));
    }

    [Fact]
    public async Task A_vehicle_put_on_the_report_after_the_clerk_decided_asks_again_and_no_issued_copy_says_its_plate()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "A red 1970 Chevelle, TX QXZ 4821, left north."));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        Assert.Equal(0, (await WorkbenchAsync(copyId)).Undecided);

        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, await OldCarAsync());
        var copy = await WorkbenchAsync(copyId);
        Assert.Equal(1, copy.Undecided);
        Assert.True(copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single().ChangedSinceDecided);

        ActAs(UserB, AgencyA);
        Assert.Equal("release.changed", (await Assert.ThrowsAsync<DomainException>(() => IssueAsync(copyId))).Code);
        ActAs(UserA, AgencyA);
        await DecideAllAsync(copyId);
        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);
        var text = await IssuedTextAsync(copyId);
        Assert.Contains("A red 1970 Chevelle, TX [Withheld: Gov't Code 552.130], left north.", text);
        Assert.DoesNotContain("4821", text);
    }

    [Fact]
    public async Task Outside_texas_a_vehicles_numbers_are_withheld_under_the_neutral_reason()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await OnReportAsync(InvolvementOwnerTypes.Incident, report.IncidentId, await OldCarAsync());

        Assert.Equal([Plate], await WithheldOfAsync(report, $"Plate {Plate} left north.", ReleaseReasons.Identifier));
    }
}

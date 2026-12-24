using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// The property section of the incident report print (1.7, write-flow audit item 1) through the real pipeline: each
/// item on the report in each role, as the report records it, read through the incident page's own query, so a
/// printer without property.read gets the section named as left out and one without vehicle.read never sees a
/// vehicle's identifiers.
/// </summary>
public sealed class IncidentPrintPropertyTests : MasterIndexHarness
{
    private const string Vin = "1HGCM82633A004352";

    private static PropertyItemDetailsInput Laptop() => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = "Dell",
        Model = "Latitude 5440",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = "C02XK1234",
        OwnerAppliedNumber = "TX123ABC",
        Color = "Black",
        Description = "Laptop in a grey sleeve",
    };

    private static PropertyItemDetailsInput Cash() => new()
    {
        PropertyDescriptionCode = "20",
        IsIdentifiable = false,
        SerialNumberState = PropertySerialStates.None,
    };

    private static DateTime LocalToday => IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null));

    private Task<Guid> Role(string value) => RoleAsync(PicklistTypes.PropertyInvolvementRole, value);

    private async Task<Guid> ItemAsync(PropertyItemDetailsInput details) => (await Send(new CreatePropertyItemCommand(details))).Id;

    private static HashSet<string> AllBut(string permission) => Permissions.All.Where(p => p != permission).ToHashSet();

    private static ReportTable PropertyTable(RecordReport report) =>
        Assert.IsType<ReportTable>(Assert.Single(report.Sections.Single(s => s.Code == PrintSections.Property).Blocks));

    [Fact]
    public async Task The_print_lists_each_item_in_each_role_as_the_report_records_it()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync(number: "26-PRINTPROP1");
        var laptop = await ItemAsync(Laptop());
        var cash = await ItemAsync(Cash());
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null,
            new ReportPropertyFactsInput { Quantity = 1, Value = 1800 }));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, cash, await Role("7"), null,
            new ReportPropertyFactsInput { IsValueUnknown = true }));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("5"), LocalToday));
        var roles = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!
            .DistinctBy(p => p.RoleValue).ToDictionary(p => p.RoleValue, p => p.RoleLabel);

        var report = await Send(new PrintIncidentReportCommand(incident));

        // Nobody answered whether this is family violence, and nothing on it says that it might be.
        Assert.Equal([PrintSections.Front, .. PrintSections.Incident.Where(s => s != PrintSections.FamilyViolence)], report.Sections.Select(s => s.Code));
        var table = PropertyTable(report);
        Assert.Equal(["Item", "Description", "Role", "Serial number", "Quantity", "Value"], table.Headers);
        var laptopLabel = NibrsCodes.PropertyDescription.MeaningOf("07");
        // By item number then role, as the incident page lists them: the laptop stolen and then recovered is two rows.
        var rows = table.Rows.Select(r => r.ToArray()).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(["1.", "1.", "2."], rows.Select(r => r[0]![..2]));
        // Within item 1, the roles in the order of their labels, as the query sorts them.
        Assert.Equal(new[] { roles["5"], roles["7"] }.Order(StringComparer.Ordinal).ToArray(),
            rows.Take(2).Select(r => r[2]!.Split(',')[0]).ToArray());
        var stolen = rows.Single(r => r[0]!.StartsWith("1.") && r[2] == roles["7"]);
        Assert.Equal($"1. Dell Latitude 5440 ({laptopLabel})", stolen[0]);
        Assert.Equal("Black; Laptop in a grey sleeve", stolen[1]);
        Assert.Equal("C02XK1234 (owner-applied TX123ABC)", stolen[3]);
        Assert.Equal("1", stolen[4]);
        Assert.Equal("$1,800", stolen[5]);
        var recovered = rows.Single(r => r[0]!.StartsWith("1.") && r != stolen);
        Assert.Equal($"{roles["5"]}, {ReportPrinter.Date(LocalToday)}", recovered[2]);
        Assert.Equal("Not recorded", recovered[5]);
        var money = rows.Single(r => r[0]!.StartsWith("2."));
        Assert.Equal($"2. {NibrsCodes.PropertyDescription.MeaningOf("20")}", money[0]);
        Assert.Null(money[1]);
        Assert.Equal("None", money[3]);
        Assert.Null(money[4]);
        Assert.Equal("Unknown", money[5]);

        await using var db = CreateDb();
        Assert.Contains(PrintSections.Property, (await db.RecordOutputs.IgnoreQueryFilters().SingleAsync()).Sections.Split(','));
    }

    [Fact]
    public async Task A_report_with_no_property_says_so()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync(number: "26-PRINTPROP2");

        var report = await Send(new PrintIncidentReportCommand(incident, Sections: [PrintSections.Property]));

        Assert.Equal([PrintSections.Front, PrintSections.Property], report.Sections.Select(s => s.Code));
        var table = PropertyTable(report);
        Assert.Empty(table.Rows);
        Assert.Equal("No property on this report.", table.Empty);
    }

    [Fact]
    public async Task A_printer_without_property_read_gets_the_section_named_as_left_out_and_none_of_the_items()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync(number: "26-PRINTPROP3");
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()), await Role("7"), null,
            new ReportPropertyFactsInput { Value = 1800 }));

        ActWith(AllBut(Permissions.PropertyRead));
        var report = await Send(new PrintIncidentReportCommand(incident));
        ActWith(null);

        Assert.DoesNotContain(report.Sections, s => s.Code == PrintSections.Property);
        Assert.Contains($"{PrintSections.Label(PrintSections.Property)} (no permission)", report.NotIncluded);
        // Every word the report prints (a serialised report would hold no table cells: its blocks are abstract).
        var printed = string.Join("\n", RecordPrintFlowTests.AllText(report));
        Assert.DoesNotContain("C02XK1234", printed);
        Assert.DoesNotContain("Latitude", printed);
        await using var db = CreateDb();
        Assert.DoesNotContain(PrintSections.Property, (await db.RecordOutputs.IgnoreQueryFilters().SingleAsync()).Sections.Split(','));
    }

    [Fact]
    public async Task A_vehicles_identifiers_print_only_to_a_reader_of_vehicles()
    {
        ActAs(UserA, AgencyA);
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known,
            Vin = Vin,
            ModelYear = 2003,
            MakeCode = "HOND",
            Model = "Accord",
            PrimaryColorCode = "SIL",
            VehicleTypeCode = VehicleTypes.Automobile,
        }))).Id;
        var car = await ItemAsync(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "03",
            IsIdentifiable = true,
            SerialNumberState = PropertySerialStates.Unknown,
            Description = "Taken from the driveway",
            VehicleId = vehicle,
        });
        var incident = await CreateIncidentAsync(number: "26-PRINTPROP4");
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, car, await Role("7"), null,
            new ReportPropertyFactsInput { Value = 4000 }));

        var full = PropertyTable(await Send(new PrintIncidentReportCommand(incident, Sections: [PrintSections.Property])));
        ActWith(AllBut(Permissions.VehicleRead));
        var withheldReport = await Send(new PrintIncidentReportCommand(incident, Sections: [PrintSections.Property]));
        ActWith(null);

        Assert.StartsWith(Vin, Assert.Single(full.Rows)[3]);
        var row = Assert.Single(PropertyTable(withheldReport).Rows);
        Assert.Equal("Not shown", row[3]);
        Assert.Equal($"1. {NibrsCodes.PropertyDescription.MeaningOf("03")}", row[0]);
        // What the report says about the item still prints; the vehicle's VIN, make and model do not.
        Assert.Equal("Taken from the driveway", row[1]);
        Assert.Equal("$4,000", row[5]);
        var printed = string.Join("\n", RecordPrintFlowTests.AllText(withheldReport));
        Assert.DoesNotContain(Vin, printed);
        Assert.DoesNotContain("Accord", printed);
    }

    [Fact]
    public async Task An_agency_that_left_sections_out_prints_every_other_section_by_default_the_property_section_included()
    {
        // The agency's setting lists the sections it left out (#424, option 3), so the property section, which no stored
        // value names, prints by default; a print that asks for sections still gets exactly those.
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync(number: "26-PRINTPROP5");
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()), await Role("7"), null,
            new ReportPropertyFactsInput { Quantity = 1, Value = 900 }));
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.IncidentPrintSectionsOff, "narratives,case"));
            await db.SaveChangesAsync();
        }

        var byDefault = await Send(new PrintIncidentReportCommand(incident));
        var asked = await Send(new PrintIncidentReportCommand(incident, Sections: [PrintSections.Narratives]));

        Assert.Equal([PrintSections.Front, PrintSections.Persons, PrintSections.Offenses, PrintSections.Property, PrintSections.Attachments,
                PrintSections.Links],
            byDefault.Sections.Select(s => s.Code));
        Assert.Single(PropertyTable(byDefault).Rows);
        Assert.Equal([PrintSections.Front, PrintSections.Narratives], asked.Sections.Select(s => s.Code));
    }
}

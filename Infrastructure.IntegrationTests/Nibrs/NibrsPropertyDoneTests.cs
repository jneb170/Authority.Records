using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using static System.FormattableString;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The roadmap's done test for 1.10N (specification, "Acceptance criteria" and "Testing plan", PR 4e): a burglary with
/// stolen and recovered items, a robbery, a 35A and 35B seizure with drug lines and a pipe, and a completed 240 with its
/// vehicle, each entered through the commands a user's entry sends (the incident with its location, date and narrative,
/// its NIBRS segments, the property items and their links) and then opened, pass every NIBRS rule: no finding in any
/// segment, error or warning, and the Property Segments the projection reports are the expected ones.
/// </summary>
public sealed class NibrsPropertyDoneTests : MasterIndexHarness
{
    /// <summary>The incidents occurred on 15 June 2026; recoveries are dated after it and before today.</summary>
    private static readonly DateTime OccurredOn = new(2026, 6, 15, 22, 30, 0, DateTimeKind.Utc);

    private const string Stolen = NibrsCodes.LossStolen;
    private const string Recovered = NibrsCodes.LossRecovered;
    private const string Seized = NibrsCodes.LossSeized;

    /// <summary>The factory <see cref="CreateIncidentCommand"/> uses, as the host registers it.</summary>
    protected override void ConfigureServices(IServiceCollection services) => services.AddScoped<IncidentFactory>();

    private static IncidentOffenseDetails Completed(string location) => new()
    {
        AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = location,
    };

    /// <summary>
    /// A draft incident as the New Incident page creates it, with where and when it occurred and its narrative, the fields
    /// the agency needs before the report is opened.
    /// </summary>
    private async Task<Guid> NewIncidentAsync(string description)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var details = new IncidentDetails { IncidentNum = "", LocalNum = "", Description = description };
        var recordNumber = await Send(new CreateIncidentCommand(details));
        var locationNumber = await Send(new CreateLocationCommand("Main St", "Austin", StreetNumber: "100"));
        Guid incidentId, locationId;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.RecordNumber == recordNumber);
            incidentId = incident.Id;
            details = incident.Details;
            locationId = await db.Locations.Where(l => l.RecordNumber == locationNumber).Select(l => l.Id).SingleAsync();
        }

        await Send(new UpdateIncidentDetailsCommand(incidentId, details, LocationId: locationId, OccurredOn: OccurredOn));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Original", description));
        return incidentId;
    }

    private async Task<Guid> ItemAsync(string code, bool identifiable = false, string? serial = null, Guid? vehicleId = null) =>
        (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = code,
            IsIdentifiable = identifiable,
            SerialNumberState = serial is not null ? PropertySerialStates.Known
                : vehicleId is not null ? PropertySerialStates.Unknown
                : PropertySerialStates.None,
            SerialNumber = serial,
            VehicleId = vehicleId,
        }))).Id;

    private async Task LinkAsync(Guid incidentId, Guid itemId, string lossType, long? value, DateTime? on = null,
        IReadOnlyList<ReportPropertyDrugLineInput>? drugs = null) =>
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, itemId,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, lossType), on,
            new ReportPropertyFactsInput { Quantity = 1, Value = value, DrugLines = drugs }));

    private async Task<ReportPropertyDrugLineInput> DrugLineAsync(string type, decimal quantity, string measurement) =>
        new(await RoleAsync(PicklistTypes.DrugType, type), quantity, await RoleAsync(PicklistTypes.DrugMeasurement, measurement));

    /// <summary>
    /// Opens the report the officer entered as a draft, then returns its NIBRS view after asserting it has no finding at
    /// all; a failure lists every finding with its segment and item.
    /// </summary>
    private async Task<IncidentNibrsDto> PassingAsync(Guid incidentId)
    {
        await Send(new OpenIncidentCommand(incidentId));
        var dto = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.True(dto.Findings.Count == 0, "Expected no finding, got: " + string.Join("; ",
            dto.Findings.Select(f => $"{f.ErrorNumber} ({f.Segment}) {f.ItemLabel}: {f.Message}")));
        return dto;
    }

    /// <summary>
    /// The reported Property Segments, one line each, written in the invariant culture: DE 14, then DE 15 = DE 16 (@ DE 17),
    /// DE 18 and 19, DE 20 to 22.
    /// </summary>
    private static List<string> Segments(IncidentNibrsDto dto) =>
        dto.Property!.Segments!.Select(s => string.Join(" ", new[]
            {
                s.LossType,
                string.Join(",", s.Descriptions.Select(d => Invariant($"{d.Code}={d.Value}{(d.DateRecovered is { } r ? Invariant($"@{r:yyyy-MM-dd}") : "")}"))),
                s.StolenVehicles is { } stolen ? $"stolen vehicles {stolen}" : null,
                s.RecoveredVehicles is { } recovered ? $"recovered vehicles {recovered}" : null,
                s.Drugs.Count == 0 ? null : "drugs " + string.Join(",", s.Drugs.Select(d => Invariant($"{d.DrugType} {d.Quantity:0.###} {d.Measurement}"))),
            }.Where(part => !string.IsNullOrEmpty(part))))
            .ToList();

    [Fact]
    public async Task A_burglary_with_stolen_and_recovered_items_passes_every_rule()
    {
        var incidentId = await NewIncidentAsync("Residential burglary, rear door forced; laptop found at a pawn shop.");
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "220", Completed("20") with { MethodOfEntry = "F" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["220"], Age = "52", Sex = "M", Race = "W", Ethnicity = "N", ResidentStatus = "R",
        }));
        await Send(new AddUnknownOffenderCommand(incidentId));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        var laptop = await ItemAsync("07", identifiable: true, serial: "C02XK1ZZJG5H");
        await LinkAsync(incidentId, laptop, Stolen, 900);
        await LinkAsync(incidentId, laptop, Recovered, 700, on: new DateTime(2026, 6, 20));
        await LinkAsync(incidentId, await ItemAsync("17"), Stolen, 1500);
        await LinkAsync(incidentId, await ItemAsync("26", identifiable: true, serial: "TV55-0042871"), Stolen, 800);

        var dto = await PassingAsync(incidentId);
        Assert.Equal(["5 07=700@2026-06-20", "7 07=900,17=1500,26=800"], Segments(dto));
    }

    [Fact]
    public async Task A_robbery_passes_every_rule()
    {
        var incidentId = await NewIncidentAsync("Street robbery at gunpoint: cash and a necklace taken.");
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Completed("13") with { Weapons = [new NibrsWeapon("12")] }));
        // The offender first: the victim's relationship (DE 34) names offender 01.
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W", Ethnicity = "N" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["120"], Age = "40", Sex = "F", Race = "W", Ethnicity = "N", ResidentStatus = "R",
            Injuries = ["N"], Relationships = [new NibrsRelationship(1, "ST")],
        }));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        await LinkAsync(incidentId, await ItemAsync(NibrsCodes.PropertyMoney), Stolen, 120);
        await LinkAsync(incidentId, await ItemAsync("17"), Stolen, 350);

        var dto = await PassingAsync(incidentId);
        Assert.Equal(["7 17=350,20=120"], Segments(dto));
    }

    [Fact]
    public async Task A_35A_and_35B_seizure_with_drug_lines_and_a_pipe_passes_every_rule()
    {
        var incidentId = await NewIncidentAsync("Traffic stop: marijuana, crack cocaine and a glass pipe found in the console.");
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "35A", Completed("13") with { CriminalActivities = ["P"] }));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "35B", Completed("13") with { CriminalActivities = ["P"] }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails { VictimType = "S", OffenseCodes = ["35A", "35B"] }));
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "24", Sex = "M", Race = "B", Ethnicity = "N" }));

        await LinkAsync(incidentId, await ItemAsync("10"), Seized, null, drugs: [await DrugLineAsync("E", 28.5m, "GM")]);
        await LinkAsync(incidentId, await ItemAsync("10"), Seized, null, drugs: [await DrugLineAsync("A", 2.1m, "GM")]);
        await LinkAsync(incidentId, await ItemAsync("11"), Seized, 10);

        var dto = await PassingAsync(incidentId);
        Assert.Equal(["6 10=,11=10 drugs A 2.1 GM,E 28.5 GM"], Segments(dto));
    }

    [Fact]
    public async Task A_completed_motor_vehicle_theft_with_its_vehicle_passes_every_rule()
    {
        var incidentId = await NewIncidentAsync("Car stolen from an apartment parking lot; recovered three days later with a broken window and a damaged ignition.");
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "240", Completed("18")));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["240"], Age = "31", Sex = "F", Race = "W", Ethnicity = "H", ResidentStatus = "R",
        }));
        await Send(new AddUnknownOffenderCommand(incidentId));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
            StyleCode = "4D", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }))).Id;
        var car = await ItemAsync("03", identifiable: true, vehicleId: vehicle);
        await LinkAsync(incidentId, car, Stolen, 3500);
        await LinkAsync(incidentId, car, Recovered, 2800, on: new DateTime(2026, 6, 18));

        var dto = await PassingAsync(incidentId);
        Assert.Equal(["5 03=2800@2026-06-18 recovered vehicles 1", "7 03=3500 stolen vehicles 1"], Segments(dto));
    }
}

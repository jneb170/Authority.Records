using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The parts 4.13 PR 9b added to <c>POST /api/v1/incidents/start</c>: property, vehicles, the offenses, offenders and victims,
/// the family violence section and the list of filled-in answers, and <c>POST /incidents/{id}/filled-answers/follow</c>. Over
/// the real host, each part refused as its own request would refuse it, with nothing saved.
/// </summary>
public sealed class StartReportPartsApiTests(StartReportHost host) : IClassFixture<StartReportHost>
{
    private const string Route = "/api/v1/incidents/start";

    private static readonly DateTimeOffset OccurredOn = new(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6));

    private static string Unique(string text) => $"{text}-{Guid.NewGuid():N}"[..(text.Length + 9)];

    private static string Serial() => $"SN{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    private static string Plate() => ("P" + Guid.NewGuid().ToString("N")[..6]).ToUpperInvariant();

    private static object NewPerson(string last, string first, string? dateOfBirth = null) =>
        new { nameType = "Person", lastOrBusinessName = last, firstName = first, dateOfBirth };

    /// <summary>A computer (NIBRS 07) with a known serial, as <c>POST /property</c> takes it.</summary>
    private static object Item(string serial, Guid[]? reviewed = null, string? reason = null) => new
    {
        details = new { propertyDescriptionCode = "07", isIdentifiable = true, make = "Dell", serialNumberState = "Known", serialNumber = serial },
        reviewedMatchItemIds = reviewed,
        notDuplicateReason = reason,
    };

    /// <summary>A car as <c>POST /vehicles</c> takes it: with a VIN, or with none read and a plate.</summary>
    private static object Vehicle(string? vin, string? plate = null, Guid[]? reviewed = null, string? reason = null, string? vinReason = null) => new
    {
        details = new { vinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known, vin, modelYear = 2003, makeCode = "HOND", model = "Accord", styleCode = "4D", primaryColorCode = "SIL" },
        plate = plate is null ? null : new { number = plate, stateCode = "TX" },
        reviewedMatchVehicleIds = reviewed,
        notDuplicateReason = reason,
        vinOverrideReason = vinReason,
    };

    private static object Offense(string code, string @ref = "o1", string attempted = "C", string[]? suspectedOfUsing = null) => new
    {
        @ref,
        offenseCode = code,
        details = new { attemptedCompleted = attempted, offenderSuspectedOfUsing = suspectedOfUsing ?? ["N"], biasMotivations = new[] { "88" }, locationType = "18" },
    };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
    }

    private sealed record Rows(int Incidents, int Names, int Items, int Vehicles, int ItemLinks, int VehicleLinks, int Sections, int Outbox);

    /// <summary>Everything of an agency the new parts could leave, the deleted and the hidden included.</summary>
    private async Task<Rows> RowsAsync(Guid agencyId)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new Rows(
            await db.Incidents.IgnoreQueryFilters().CountAsync(i => i.AgencyId == agencyId),
            await db.Names.IgnoreQueryFilters().CountAsync(n => n.AgencyId == agencyId),
            await db.PropertyItems.IgnoreQueryFilters().CountAsync(p => p.AgencyId == agencyId),
            await db.Vehicles.IgnoreQueryFilters().CountAsync(v => v.AgencyId == agencyId),
            await db.PropertyInvolvements.IgnoreQueryFilters().CountAsync(l => l.AgencyId == agencyId),
            await db.VehicleInvolvements.IgnoreQueryFilters().CountAsync(l => l.AgencyId == agencyId),
            await db.IncidentFamilyViolences.IgnoreQueryFilters().CountAsync(),
            await db.OutboxMessages.CountAsync());
    }

    private async Task<Incident> StoredAsync(Guid incidentId)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
    }

    /// <summary>The refusal leaves nothing, whatever its status: under 500, with the part of the page it came from.</summary>
    private async Task<JsonElement> RefusedAsync(HttpResponseMessage response, string part, Guid agency, Rows before, HttpStatusCode? status = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status is null ? (int)response.StatusCode is >= 400 and < 500 : response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        Assert.True(problem.TryGetProperty("part", out var named), text);
        Assert.Equal(part, named.GetString());
        Assert.Equal(before, await RowsAsync(agency));
        return problem;
    }

    private sealed record Scene(Guid Agency, Guid Victim, Guid Suspect, Guid Stolen, Guid Involved);

    private async Task<Scene> SceneAsync(Guid? agencyId = null)
    {
        var agency = agencyId ?? Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        return new Scene(
            agency,
            await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim"),
            await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Suspect", "Suspect"),
            await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen"),
            await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved"));
    }

    /// <summary>A car broken into: the owner, their car, what was taken from it, the offense, nobody seen, and what the page filled in.</summary>
    private static object VehicleBurglary(Scene scene, Guid startKey, object owner, string plate, object[]? filledAnswers = null) => new
    {
        startKey,
        description = "Car broken into",
        occurredOn = OccurredOn,
        occurredOnTimeZoneId = "America/Chicago",
        place = new { @new = new { streetAddress = $"100 {plate} Ln", city = "Plano" } },
        narrative = new { title = "Narrative", content = "The window was broken and a laptop taken." },
        people = new object[] { new { @ref = "p1", @new = owner, roles = new[] { new { roleId = scene.Victim } } } },
        vehicles = new object[] { new { @ref = "v1", @new = Vehicle(null, plate), roles = new object[] { new { roleId = scene.Involved, ownerRef = "p1" } } } },
        property = new object[] { new { @ref = "i1", @new = Item($"SN{plate}"), roles = new object[] { new { roleId = scene.Stolen, ownerRef = "p1", facts = new { value = 900, quantity = 1 } } } } },
        offenses = new object[] { Offense("23F") },
        unknownOffender = true,
        victims = new object[] { new { @ref = "vi1", personRef = "p1", details = new { victimType = "I", offenseCodes = new[] { "23F" } } } },
        filledAnswers = filledAnswers ?? Filled,
    };

    private static readonly object[] Filled =
    [
        new { answer = "offense", @ref = "o1", value = "23F", kind = "FromType" },
        new { answer = "7", @ref = "o1", value = "C", kind = "FromEntries" },
        new { answer = "8", @ref = "o1", value = "N", kind = "Usual" },
        new { answer = "9", @ref = "o1", value = "18", kind = "FromEntries" },
        new { answer = "36", value = "00", kind = "FromEntries" },
        new { answer = "24", @ref = "vi1", value = "23F", kind = "FromEntries" },
        new { answer = "25", @ref = "vi1", value = "I", kind = "FromEntries" },
    ];

    [Fact]
    public async Task A_vehicle_burglary_is_saved_whole_and_the_report_lists_what_was_filled_in_and_submitting_it_is_the_check()
    {
        var scene = await SceneAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, scene.Agency);
        using var client = await host.SignedInAsync(officer);
        var before = await RowsAsync(scene.Agency);
        var (owner, plate, key) = (NewPerson(Unique("Haas"), "Mia", "1990-04-05"), Plate(), Guid.NewGuid());
        var serial = $"SN{plate}";

        var started = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, key, owner, plate)), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var after = await RowsAsync(scene.Agency);
        Assert.Equal(before with { Incidents = before.Incidents + 1, Names = before.Names + 1, Items = before.Items + 1, Vehicles = before.Vehicles + 1, ItemLinks = before.ItemLinks + 1, VehicleLinks = before.VehicleLinks + 1, Outbox = after.Outbox }, after);

        // Each part is there, made by its own command, and the parts that named a person by the page's key hold their record.
        var incident = await StoredAsync(id);
        var offense = Assert.Single(incident.Offenses);
        Assert.Equal(("23F", "C"), (offense.OffenseCode, offense.AttemptedCompleted));
        Assert.True(Assert.Single(incident.Offenders).IsUnknown);
        var victim = Assert.Single(incident.Victims);
        Assert.Equal("23F", victim.OffenseCodes);
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var item = await db.PropertyInvolvements.IgnoreQueryFilters().SingleAsync(l => l.OwnerId == id);
            var vehicle = await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(l => l.OwnerId == id);
            Assert.Equal((victim.NameId, victim.NameId, 900L), (item.OwnerNameId, vehicle.OwnerNameId, item.Value));
            // The vehicle was made for a report that did not exist yet: it names none as its source.
            Assert.Null((await db.Vehicles.IgnoreQueryFilters().SingleAsync(v => v.Id == vehicle.VehicleId)).CreatedFromOwnerId);
        }
        var property = Assert.Single((await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/property"), HttpStatusCode.OK)).EnumerateArray());
        Assert.Contains(serial, property.GetRawText());

        // The list holds what the page filled in, each on the entry the save made, and nobody has checked it yet.
        Assert.Equal(
            [("24", victim.Id, "23F"), ("25", victim.Id, "I"), ("36", incident.Offenders.Single().Id, "00"), ("7", offense.Id, "C"), ("8", offense.Id, "N"), ("9", offense.Id, "18"), ("offense", offense.Id, "23F")],
            incident.FilledAnswers.Select(a => (a.Answer, a.EntryId, a.Value)).OrderBy(a => a.Answer, StringComparer.Ordinal));
        Assert.Equal(FilledAnswerKind.Usual, incident.FilledAnswers.Single(a => a.Answer == "8").Kind);
        Assert.Null(incident.StateAnswersCheckedOnUtc);

        // The same request again is the saved report; with one answer more listed, it is an addition after a save.
        var again = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, key, owner, plate)), HttpStatusCode.OK);
        Assert.True(again.GetProperty("alreadyStarted").GetBoolean());
        var added = await Problem.ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, key, owner, plate, Filled[..3])), HttpStatusCode.Conflict);
        Assert.Equal("report.already-started", Problem.Code(added));
        Assert.Equal(after, await RowsAsync(scene.Agency) with { Outbox = after.Outbox });

        // Submitting the report is the officer's check of what was filled in, with who and when (E14; ruling 2 of 27 December 2026).
        var submitted = await client.PostAsync($"/api/v1/incidents/{id}/review/submit", new { });
        Assert.True(submitted.IsSuccessStatusCode, await submitted.Content.ReadAsStringAsync());
        var sent = await StoredAsync(id);
        Assert.NotNull(sent.StateAnswersCheckedOnUtc);
        Assert.Equal(officer.UserId, sent.StateAnswersCheckedByUserId);
        // Checked, the answers are still the ones nobody chose: the list is the record of that.
        Assert.Equal(7, sent.FilledAnswers.Count);
    }

    [Fact]
    public async Task A_stolen_vehicle_is_the_property_item_that_names_the_vehicle_the_same_request_makes()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var before = await RowsAsync(scene.Agency);
        object Request(object[] vehicles, object[] property) => new
        {
            startKey = Guid.NewGuid(), description = "Car taken from the driveway", occurredOn = OccurredOn, vehicles, property, offenses = new object[] { Offense("240") }, unknownOffender = true,
        };
        // The page sends the item as identifiable; the save makes it one that cannot be told apart, so it stays the agency's own.
        object Car(string? vehicleRef) => new
        {
            @ref = "i1", vehicleRef,
            @new = new { details = new { propertyDescriptionCode = "03", isIdentifiable = true, serialNumberState = "Unknown" } },
            roles = new object[] { new { roleId = scene.Stolen, facts = new { value = 8000 } } },
        };

        // A vehicle is on the report in a role, or as the item that names it.
        var alone = await Problem.ReadAsync(await client.PostAsync(Route, Request([new { @ref = "v1", @new = Vehicle(VehicleApiTests.NewVin()) }], [Car(null)])), HttpStatusCode.BadRequest);
        Assert.True(alone.GetProperty("errors").TryGetProperty("Vehicles", out _), alone.GetRawText());
        var unnamed = await Problem.ReadAsync(await client.PostAsync(Route, Request([], [Car("v9")])), HttpStatusCode.BadRequest);
        Assert.True(unnamed.GetProperty("errors").TryGetProperty("Property", out _), unnamed.GetRawText());
        Assert.Equal(before, await RowsAsync(scene.Agency));

        var started = await ReadAsync(await client.PostAsync(Route, Request([new { @ref = "v1", @new = Vehicle(VehicleApiTests.NewVin()) }], [Car("v1")])), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var link = await db.PropertyInvolvements.IgnoreQueryFilters().SingleAsync(l => l.OwnerId == id);
        var item = await db.PropertyItems.IgnoreQueryFilters().SingleAsync(p => p.Id == link.PropertyItemId);
        var vehicle = await db.Vehicles.IgnoreQueryFilters().SingleAsync(v => v.AgencyId == scene.Agency);
        Assert.Equal((vehicle.Id, false), (item.VehicleId, item.IsIdentifiable));
        // A stolen vehicle is property on the report, not a vehicle in a role (roadmap 1.9, D24).
        Assert.Empty(await db.VehicleInvolvements.IgnoreQueryFilters().Where(l => l.OwnerId == id).ToListAsync());
    }

    /// <summary>
    /// A stolen trailer, as its page sends it (roadmap 4.13, entry by type, PR 12a): no motor vehicle, so a theft (23H) with an item
    /// of its own that names no vehicle, and the vehicle beside it in a role; found again, the item is recovered too.
    /// </summary>
    [Fact]
    public async Task A_stolen_trailer_is_a_theft_with_an_item_of_its_own_and_the_vehicle_in_a_role()
    {
        var scene = await SceneAsync();
        var victimVehicle = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.VehicleInvolvementRole, VehicleInvolvementRoles.VictimVehicle, "Victim vehicle");
        var recovered = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossRecovered, "Recovered");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var type = (await ReadAsync(await client.GetAsync("/api/v1/entry-types/for-entry"), HttpStatusCode.OK)).GetProperty("types").EnumerateArray()
            .Single(t => t.GetProperty("pattern").GetString() == EntryPatterns.StolenVehicle).GetProperty("id").GetGuid();
        var before = await RowsAsync(scene.Agency);
        var facts = new { value = 4200, isValueUnknown = false };
        object Request(object vehicle) => new
        {
            startKey = Guid.NewGuid(), entryTypeId = type, description = "Trailer taken from the yard", occurredOn = OccurredOn, occurredOnTimeZoneId = "America/Chicago",
            vehicles = new object[] { new { @ref = "vehicle", @new = vehicle, roles = new object[] { new { roleId = victimVehicle } } } },
            property = new object[]
            {
                new
                {
                    @ref = "vehicle-item", @new = new { details = new { propertyDescriptionCode = "78", isIdentifiable = false, serialNumberState = "Unknown", make = "Big Tex" } },
                    roles = new object[] { new { roleId = scene.Stolen, facts }, new { roleId = recovered, involvedOn = "2026-11-21", facts } },
                },
            },
            offenses = new object[] { Offense("23H") }, unknownOffender = true,
            filledAnswers = new object[] { new { answer = "offense", @ref = "o1", kind = "FromEntries", value = "23H" } },
        };

        // The vehicle refused: nothing of the report is saved, and the error names the vehicle's field.
        var refused = await Problem.ReadAsync(await client.PostAsync(Route, Request(new { details = new { vinState = VehicleVinStates.Unknown, vehicleTypeCode = "Spaceship" } })), HttpStatusCode.BadRequest);
        Assert.Contains(refused.GetProperty("errors").EnumerateObject(), e => e.Name.StartsWith("Vehicles[0].New", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, await RowsAsync(scene.Agency));

        var started = await ReadAsync(
            await client.PostAsync(Route, Request(new { details = new { vinState = VehicleVinStates.Unknown, vehicleTypeCode = VehicleTypes.Trailer } })), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK);
        var offense = Assert.Single(nibrs.GetProperty("offenses").EnumerateArray());
        Assert.Equal("23H", offense.GetProperty("offenseCode").GetString());
        var segments = nibrs.GetProperty("property").GetProperty("segments").EnumerateArray().ToDictionary(s => s.GetProperty("lossType").GetString()!);
        Assert.Equal([NibrsCodes.LossRecovered, NibrsCodes.LossStolen], segments.Keys.Order());
        // No count of stolen vehicles: it is none for the state report.
        Assert.Equal(JsonValueKind.Null, segments[NibrsCodes.LossStolen].GetProperty("stolenVehicles").ValueKind);
        Assert.DoesNotContain(nibrs.GetProperty("findings").EnumerateArray(), f => f.GetProperty("segment").GetString() == "Property");

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var link = await db.VehicleInvolvements.IgnoreQueryFilters().SingleAsync(l => l.OwnerId == id);
        var item = await db.PropertyItems.IgnoreQueryFilters().SingleAsync(p => p.AgencyId == scene.Agency);
        Assert.Equal((victimVehicle, (Guid?)null), (link.RoleId, item.VehicleId));
    }

    /// <summary>The parts of a burglary and of vandalism, as their pages send them (roadmap 4.13, entry by type, PR 12a).</summary>
    private static object Building(string code, string? methodOfEntry, Guid role, string kind, object facts, object[] filledAnswers) => new
    {
        startKey = Guid.NewGuid(), description = "The back door of the shop", occurredOn = OccurredOn,
        property = new object[]
        {
            new
            {
                @ref = "i1", @new = new { details = new { propertyDescriptionCode = kind, isIdentifiable = true, serialNumberState = "Unknown" } },
                roles = new object[] { new { roleId = role, facts } },
            },
        },
        offenses = new object[]
        {
            new
            {
                @ref = "o1", offenseCode = code,
                details = new
                {
                    attemptedCompleted = "C", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" },
                    locationType = methodOfEntry is null ? "20" : "19", methodOfEntry, premisesEntered = methodOfEntry is null ? (int?)null : 3,
                },
            },
        },
        unknownOffender = true,
        filledAnswers,
    };

    [Fact]
    public async Task A_burglary_is_saved_with_how_they_got_in_and_a_vehicle_taken_as_an_item()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var before = await RowsAsync(scene.Agency);
        object Method(string value) => new { answer = "11", @ref = "o1", value, kind = "FromEntries" };
        // Rooms or units entered (10) is always the officer's own: the list takes no such entry, and nothing is saved.
        object[] rooms = [Method("F"), new { answer = "10", @ref = "o1", value = "3", kind = "FromEntries" }];
        var refused = await Problem.ReadAsync(await client.PostAsync(Route, Building("220", "F", scene.Stolen, "37", new { value = 9000 }, rooms)), HttpStatusCode.BadRequest);
        Assert.True(refused.GetProperty("errors").TryGetProperty("FilledAnswers", out _), refused.GetRawText());
        Assert.Equal(before, await RowsAsync(scene.Agency));

        var started = await ReadAsync(await client.PostAsync(Route, Building("220", "F", scene.Stolen, "37", new { value = 9000 }, [Method("F")])), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var incident = await StoredAsync(id);
        var offense = Assert.Single(incident.Offenses);
        Assert.Equal(("220", "C", "F", 3, "19"), (offense.OffenseCode, offense.AttemptedCompleted, offense.MethodOfEntry, offense.PremisesEntered, offense.LocationType));
        Assert.Equal(("11", "F"), Assert.Single(incident.FilledAnswers.Select(a => (a.Answer, a.Value))));
        // The truck is an item of the report: no vehicle is made for it.
        Assert.Equal(before with { Incidents = before.Incidents + 1, Items = before.Items + 1, ItemLinks = before.ItemLinks + 1 }, await RowsAsync(scene.Agency) with { Outbox = before.Outbox });
    }

    [Fact]
    public async Task Vandalism_is_saved_with_what_was_damaged_and_the_cost_to_put_it_right()
    {
        var scene = await SceneAsync();
        var damaged = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossDamaged, "Damaged");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));

        // A building can be damaged, where it could never be taken (error 390).
        var started = await ReadAsync(await client.PostAsync(Route, Building("290", null, damaged, "29", new { value = 450 }, [])), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var offense = Assert.Single((await StoredAsync(id)).Offenses);
        Assert.Equal(("290", "C", null), (offense.OffenseCode, offense.AttemptedCompleted, offense.MethodOfEntry));
        using var scope = host.Services.CreateScope();
        var link = await scope.ServiceProvider.GetRequiredService<AppDbContext>().PropertyInvolvements.IgnoreQueryFilters().SingleAsync(l => l.OwnerId == id);
        Assert.Equal((damaged, 450L), (link.RoleId, link.Value));
    }

    /// <summary>Drugs, drug equipment and a handgun of one stop, as the page of drugs or a weapon sends them (roadmap 4.13, PR 12b).</summary>
    private static object Found(Guid seized, Guid evidence, Guid drugType, Guid measure, decimal quantity)
    {
        object Thing(string @ref, string kind, Guid role, object facts) => new
        {
            @ref, @new = new { details = new { propertyDescriptionCode = kind, isIdentifiable = false, serialNumberState = "Unknown" } },
            roles = new object[] { new { roleId = role, facts } },
        };
        object Doing(string @ref, string code, string[] activities, object[] weapons) => new
        {
            @ref, offenseCode = code,
            details = new
            {
                attemptedCompleted = "C", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" }, locationType = "18",
                criminalActivities = activities, weapons,
            },
        };
        return new
        {
            startKey = Guid.NewGuid(), description = "Traffic stop, drugs and a handgun in the car", occurredOn = OccurredOn,
            property = new[]
            {
                Thing("i1", "10", seized, new { drugLines = new object[] { new { drugTypeId = drugType, quantity, measurementId = measure } } }),
                Thing("i2", "11", seized, new { isValueUnknown = true }),
                Thing("i3", "13", evidence, new { isValueUnknown = true }),
            },
            offenses = new[]
            {
                Doing("o1", "35A", ["P", "D"], []), Doing("o2", "35B", ["P"], []),
                Doing("o3", "520", ["P"], [new { code = "12", automatic = false }]),
            },
            unknownOffender = true,
            // Society, one entry for all three and of no person.
            victims = new object[] { new { @ref = "vi1", details = new { victimType = "S", offenseCodes = new[] { "35A", "35B", "520" } } } },
            filledAnswers = new object[]
            {
                new { answer = "13", @ref = "o3", value = "12", kind = "FromEntries" },
                new { answer = "24", @ref = "vi1", value = "35A,35B,520", kind = "FromEntries" },
                new { answer = "25", @ref = "vi1", value = "S", kind = "FromType" },
            },
        };
    }

    [Fact]
    public async Task Drugs_drug_equipment_and_a_weapon_are_saved_in_one_request_and_the_state_report_takes_them()
    {
        var scene = await SceneAsync();
        var seized = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized, "Seized");
        var evidence = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.PropertyInvolvementRole, "EVIDENCE", "Evidence");
        var marijuana = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.DrugType, "E", "Marijuana");
        var gram = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.DrugMeasurement, "GM", "Gram");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var before = await RowsAsync(scene.Agency);

        // An amount the report's own rule refuses takes the whole save with it.
        var refused = await Problem.ReadAsync(await client.PostAsync(Route, Found(seized, evidence, marijuana, gram, 1.23456m)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(("report.property.drugs", "property[0]"), (Problem.Code(refused), refused.GetProperty("part").GetString()));
        Assert.Equal(before, await RowsAsync(scene.Agency));

        var started = await ReadAsync(await client.PostAsync(Route, Found(seized, evidence, marijuana, gram, 2.5m)), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var incident = await StoredAsync(id);
        Assert.Equal(["35A", "35B", "520"], incident.Offenses.Select(o => o.OffenseCode).Order());
        Assert.Null(Assert.Single(incident.Victims).NameId);
        Assert.Equal(["13", "24", "25"], incident.FilledAnswers.Select(a => a.Answer).Order());

        var items = (await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/property"), HttpStatusCode.OK)).EnumerateArray().ToList();
        var drug = items.Single(i => i.GetProperty("propertyDescriptionCode").GetString() == "10");
        var line = Assert.Single(drug.GetProperty("drugLines").EnumerateArray());
        Assert.Equal(("E", 2.5m, "GM"), (line.GetProperty("drugTypeCode").GetString(), line.GetProperty("quantity").GetDecimal(), line.GetProperty("measurementCode").GetString()));

        // Nothing left for the state report to refuse but this agency's ORI (101): the weapon, as evidence, is no property of 520.
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK);
        var errors = nibrs.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("severity").GetString() == "Error" && f.GetProperty("errorNumber").GetString() != "101").Select(f => f.GetRawText());
        Assert.True(!errors.Any(), string.Join('\n', errors));
        var segment = Assert.Single(nibrs.GetProperty("property").GetProperty("segments").EnumerateArray());
        Assert.Equal(NibrsCodes.LossSeized, segment.GetProperty("lossType").GetString());
        Assert.Equal(["10", "11"], segment.GetProperty("descriptions").EnumerateArray().Select(d => d.GetProperty("code").GetString()).Order());
    }

    [Fact]
    public async Task A_missing_person_is_saved_in_the_agencys_role_with_what_they_wore_and_the_report_files_no_offense()
    {
        var scene = await SceneAsync();
        var missing = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.NameInvolvementRole, "MissingPerson", "Missing Person");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));

        var started = await ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Did not come home from school",
            people = new object[]
            {
                new
                {
                    @ref = "p1", @new = NewPerson(Unique("Okafor"), "Ada", "2012-03-04"),
                    roles = new[] { new { roleId = missing, descriptionAtTime = "Red hoodie, gray backpack" } },
                },
            },
        }), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var incident = await StoredAsync(id);
        Assert.Empty(incident.Offenses);
        Assert.Empty(incident.Victims);
        Assert.Empty(incident.FilledAnswers);
        var person = Assert.Single((await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/persons"), HttpStatusCode.OK)).GetProperty("people").EnumerateArray());
        Assert.Equal(("MissingPerson", "Red hoodie, gray backpack"), (person.GetProperty("roleValue").GetString(), person.GetProperty("descriptionAtTime").GetString()));
    }

    [Fact]
    public async Task Found_property_is_saved_in_the_role_Found_with_no_offense_and_is_no_property_of_the_state_report()
    {
        var scene = await SceneAsync();
        var found = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.PropertyInvolvementRole, "FOUND", "Found");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));

        var started = await ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Laptop left on a bench",
            property = new object[] { new { @ref = "i1", @new = Item(Serial()), roles = new[] { new { roleId = found, facts = new { isValueUnknown = false } } } } },
        }), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        Assert.Empty((await StoredAsync(id)).Offenses);
        var item = Assert.Single((await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/property"), HttpStatusCode.OK)).EnumerateArray());
        Assert.Equal(("FOUND", false), (item.GetProperty("roleValue").GetString(), item.GetProperty("isValueUnknown").GetBoolean()));
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK);
        Assert.Empty(nibrs.GetProperty("property").GetProperty("segments").EnumerateArray());
    }

    [Fact]
    public async Task Every_question_about_property_and_vehicles_comes_at_once_and_the_answers_save_the_report_and_stay_on_the_trail()
    {
        var scene = await SceneAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, scene.Agency);
        using var client = await host.SignedInAsync(officer);
        var (onFile, twice, plate) = (Serial(), Serial(), Plate());
        var item = (await ReadAsync(await client.PostAsync("/api/v1/property", Item(onFile)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var car = (await ReadAsync(await client.PostAsync("/api/v1/vehicles", Vehicle(VehicleApiTests.NewVin(), plate)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var vin = VehicleApiTests.NewVin();
        var misread = vin[..8] + (vin[8] == '0' ? '1' : '0') + vin[9..];
        var before = await RowsAsync(scene.Agency);
        var key = Guid.NewGuid();
        object Request(bool answered, string? reason) => new
        {
            startKey = key,
            description = "Storage unit emptied",
            property = new object[]
            {
                new { @ref = "i1", @new = Item(onFile, answered ? [item] : null, reason), roles = new[] { new { roleId = scene.Stolen } } },
                new { @ref = "i2", @new = Item(twice), roles = new[] { new { roleId = scene.Stolen } } },
                new { @ref = "i3", @new = Item(twice, reason: reason), differentFromRefs = answered ? new[] { "i2" } : null, roles = new[] { new { roleId = scene.Stolen } } },
            },
            vehicles = new object[]
            {
                new { @ref = "v1", @new = Vehicle(null, plate, answered ? [car] : null, reason), roles = new[] { new { roleId = scene.Involved } } },
                new { @ref = "v2", @new = Vehicle(misread, vinReason: answered ? "Read off the title as printed" : null), roles = new[] { new { roleId = scene.Involved } } },
            },
        };

        var asked = await Problem.ReadAsync(await client.PostAsync(Route, Request(answered: false, reason: null)), HttpStatusCode.Conflict);

        Assert.Equal("report.possible-duplicates", Problem.Code(asked));
        var items = asked.GetProperty("property").EnumerateArray().ToList();
        Assert.Equal(["i1", "i3"], items.Select(q => q.GetProperty("ref").GetString()));
        Assert.Equal(item, Assert.Single(items[0].GetProperty("matches").EnumerateArray()).GetProperty("propertyItemId").GetGuid());
        var same = Assert.Single(items[1].GetProperty("sameAsEntries").EnumerateArray());
        Assert.Equal(("i2", 1), (same.GetProperty("ref").GetString(), same.GetProperty("index").GetInt32()));
        var vehicles = asked.GetProperty("vehicles").EnumerateArray().ToList();
        Assert.Equal(["v1", "v2"], vehicles.Select(q => q.GetProperty("ref").GetString()));
        Assert.Equal(car, Assert.Single(vehicles[0].GetProperty("matches").EnumerateArray()).GetProperty("vehicleId").GetGuid());
        Assert.Equal(VinWarningCodes.CheckDigit, Assert.Single(vehicles[1].GetProperty("vinWarnings").EnumerateArray()).GetString());
        // The question holds no serial number, plate or VIN, and nothing was saved.
        foreach (var number in new[] { onFile, twice, plate, misread })
            Assert.DoesNotContain(number, asked.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(before, await RowsAsync(scene.Agency));

        // Answered where each entry's own create takes its answer, with the reason where the agency asks for one.
        var needsReason = items.Concat(vehicles).Any(q => q.GetProperty("reasonRequired").GetBoolean());
        var started = await ReadAsync(await client.PostAsync(Route, Request(answered: true, needsReason ? "Bought as a pair, one label" : null)), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var after = await RowsAsync(scene.Agency);
        Assert.Equal((before.Items + 3, before.Vehicles + 2, before.ItemLinks + 3, before.VehicleLinks + 2), (after.Items, after.Vehicles, after.ItemLinks, after.VehicleLinks));

        // The two new items said to be two are on the trail as an item made past a match, though the index held neither.
        var trail = (await host.AuditRowsForAsync(officer.UserId)).Where(r => r.EventType == PropertyDuplicateOverrideAudit.EventType).ToList();
        using var scope = host.Services.CreateScope();
        var made = await scope.ServiceProvider.GetRequiredService<AppDbContext>().PropertyInvolvements.IgnoreQueryFilters()
            .Where(l => l.OwnerId == id).OrderBy(l => l.ItemNumber).Select(l => l.PropertyItemId).ToListAsync();
        Assert.Contains(trail, r => r.AggregateId == made[0] && r.Payload!.Contains(item.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(trail, r => r.AggregateId == made[2] && r.Payload!.Contains(made[1].ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(await host.AuditRowsForAsync(officer.UserId), r => r.EventType == VehicleDuplicateOverrideAudit.EventType && r.Payload!.Contains(car.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("the other's VIN, in the reason for two")]
    [InlineData("the other's plate, in the reason for a VIN")]
    [InlineData("a later one's VIN")]
    public async Task A_reason_that_repeats_a_number_of_another_vehicle_of_the_request_is_refused(string which)
    {
        var scene = await SceneAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, scene.Agency);
        using var client = await host.SignedInAsync(officer);
        var (plate, vin, other) = (Plate(), VehicleApiTests.NewVin(), VehicleApiTests.NewVin());
        var misread = other[..8] + (other[8] == '0' ? '1' : '0') + other[9..];
        var before = await RowsAsync(scene.Agency);
        // The second car shows the first one's plate, so the two are asked about; the index holds neither.
        object Request(string? reason, string? vinReason, string? first = null) => new
        {
            startKey = Guid.NewGuid(),
            description = "Two cars, one plate",
            vehicles = new object[]
            {
                new { @ref = "v1", @new = Vehicle(vin, plate, reason: first), roles = new[] { new { roleId = scene.Involved } } },
                new { @ref = "v2", @new = Vehicle(vinReason is null ? null : misread, plate, reason: reason, vinReason: vinReason), differentFromRefs = new[] { "v1" }, roles = new[] { new { roleId = scene.Involved } } },
            },
        };
        const string plain = "The plate was moved from one to the other";

        var (request, part) = which switch
        {
            "the other's VIN, in the reason for two" => (Request($"The other car is {vin}", null), "vehicles[1]"),
            "the other's plate, in the reason for a VIN" => (Request(plain, $"Read beside plate {plate[..3]} {plate[3..]}"), "vehicles[1]"),
            _ => (Request(plain, "As printed on the title", first: $"Not the {misread}"), "vehicles[0]"),
        };
        var refused = await RefusedAsync(await client.PostAsync(Route, request), part, scene.Agency, before, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("vehicle.reason.number", Problem.Code(refused));
        foreach (var number in new[] { vin, misread, plate })
            Assert.DoesNotContain(number, refused.GetRawText(), StringComparison.Ordinal);

        // With a reason that names no number the two are saved, and the trail holds the reason.
        await ReadAsync(await client.PostAsync(Route, Request(plain, null)), HttpStatusCode.Created);
        var trail = (await host.AuditRowsForAsync(officer.UserId)).Where(r => r.EventType == VehicleDuplicateOverrideAudit.EventType).ToList();
        Assert.Contains(plain, Assert.Single(trail).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_part_the_user_may_not_save_or_read_is_refused_with_its_part_and_saves_nothing()
    {
        var scene = await SceneAsync();
        await host.SetAgencyRolePermissionsAsync(scene.Agency, RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.PropertyWrite)]);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, scene.Agency));
        var existing = (await ReadAsync(await supervisor.PostAsync("/api/v1/property", Item(Serial())), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var stolenRole = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.VehicleInvolvementRole, VehicleInvolvementRoles.Stolen, "Stolen");
        var before = await RowsAsync(scene.Agency);
        object With(object[]? property = null, object[]? vehicles = null) => new { startKey = Guid.NewGuid(), description = "Shed broken into", property, vehicles };
        object[] roles = [new { roleId = scene.Stolen }];

        // May put property on a report, but not add to the property index: the new item is refused, the one on file is not.
        var forbidden = await RefusedAsync(await client.PostAsync(Route, With([new { propertyItemId = existing, roles }, new { @ref = "i1", @new = Item(Serial()), roles }])),
            "property[1]", scene.Agency, before, HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(forbidden));
        // An item that is not there, and a role that is not a property role, are refused before anything is saved.
        await RefusedAsync(await client.PostAsync(Route, With([new { propertyItemId = Guid.NewGuid(), roles }])), "property[0]", scene.Agency, before);
        await RefusedAsync(await client.PostAsync(Route, With([new { propertyItemId = existing, roles = new[] { new { roleId = scene.Involved } } }])), "property[0]", scene.Agency, before);
        // A stolen vehicle is not a vehicle's role.
        var asRole = await RefusedAsync(await supervisor.PostAsync(Route, With(vehicles: [new { @ref = "v1", @new = Vehicle(VehicleApiTests.NewVin()), roles = new[] { new { roleId = stolenRole } } }])),
            "vehicles[0]", scene.Agency, before);
        Assert.Equal("report.vehicle.role", Problem.Code(asRole));

        var saved = await ReadAsync(await client.PostAsync(Route, With([new { propertyItemId = existing, roles }])), HttpStatusCode.Created);
        Assert.Single(await ItemLinksAsync(saved.GetProperty("incidentId").GetGuid()));

        // A vehicle on file is put on a report only by somebody who may read the vehicle index: the questions name its records.
        var car = (await ReadAsync(await supervisor.PostAsync("/api/v1/vehicles", Vehicle(VehicleApiTests.NewVin())), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await host.SetAgencyRolePermissionsAsync(scene.Agency, RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.VehicleRead)]);
        using var unread = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        before = await RowsAsync(scene.Agency);
        await RefusedAsync(await unread.PostAsync(Route, With(vehicles: [new { vehicleId = car, roles = new[] { new { roleId = scene.Involved } } }])),
            "vehicles[0]", scene.Agency, before, HttpStatusCode.Forbidden);
        var linked = await ReadAsync(await supervisor.PostAsync(Route, With(vehicles: [new { vehicleId = car, roles = new[] { new { roleId = scene.Involved } } }])), HttpStatusCode.Created);
        using var scope = host.Services.CreateScope();
        Assert.Equal(car, (await scope.ServiceProvider.GetRequiredService<AppDbContext>().VehicleInvolvements.IgnoreQueryFilters()
            .SingleAsync(l => l.OwnerId == linked.GetProperty("incidentId").GetGuid())).VehicleId);
    }

    private async Task<List<Guid>> ItemLinksAsync(Guid incidentId)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().PropertyInvolvements.IgnoreQueryFilters()
            .Where(l => l.OwnerId == incidentId).Select(l => l.Id).ToListAsync();
    }

    /// <summary>What a role holds for its own reports covers every new part of a report that is not committed yet (E20).</summary>
    [Fact]
    public async Task A_role_that_writes_only_its_own_reports_saves_every_new_part_of_the_report_being_saved()
    {
        var scene = await SceneAsync();
        string[] own = [Permissions.IncidentWrite, Permissions.RecordsWrite];
        await host.SetAgencyRolePermissionsAsync(scene.Agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => !own.Contains(p)), .. own.Select(p => PermissionScopes.Grant(p, PermissionScope.Own))]);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));

        var saved = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, Guid.NewGuid(), NewPerson(Unique("Jorgensen"), "Nils", "1991-07-08"), Plate())), HttpStatusCode.Created);

        Assert.Equal(7, (await StoredAsync(saved.GetProperty("incidentId").GetGuid())).FilledAnswers.Count);
    }

    [Fact]
    public async Task A_demo_visitors_room_counts_each_new_item_and_vehicle_of_the_request()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency, demoVisitor: true));
        var before = await RowsAsync(scene.Agency);
        object[] roles = [new { roleId = scene.Stolen }];
        object Request(params object[] vehicles) => new
        {
            startKey = Guid.NewGuid(), description = "Bike taken", vehicles, property = new object[] { new { @ref = "i1", @new = Item(Serial()), roles } },
        };

        // The report, a new item and a new vehicle are three records, and the account may make two in the window.
        var tooMany = await Problem.ReadAsync(await client.PostAsync(Route,
            Request(new { @ref = "v1", @new = Vehicle(VehicleApiTests.NewVin()), roles = new[] { new { roleId = scene.Involved } } })), HttpStatusCode.TooManyRequests);
        Assert.Equal("demo-limit", Problem.Code(tooMany));
        Assert.Contains("room for 3 new records", tooMany.GetProperty("detail").GetString());
        Assert.Equal(before, await RowsAsync(scene.Agency));

        // What fits is saved whole.
        await ReadAsync(await client.PostAsync(Route, Request()), HttpStatusCode.Created);
        Assert.Equal(before.Items + 1, (await RowsAsync(scene.Agency)).Items);
    }

    [Fact]
    public async Task An_assault_is_saved_with_its_offender_the_victims_relationship_and_the_family_violence_section()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var before = await RowsAsync(scene.Agency);
        object Request(object familyViolence, string code = "SE") => new
        {
            startKey = Guid.NewGuid(),
            description = "Assault at home",
            occurredOn = OccurredOn,
            occurredOnTimeZoneId = "America/Chicago",
            people = new object[]
            {
                new { @ref = "p1", @new = NewPerson(Unique("Ivers"), "Ann", "1985-06-07"), roles = new[] { new { roleId = scene.Victim } } },
                new { @ref = "p2", @new = NewPerson(Unique("Ivers"), "Rob", "1983-01-02"), roles = new[] { new { roleId = scene.Suspect } } },
            },
            offenses = new object[] { new { @ref = "o1", offenseCode = "13B", details = new { attemptedCompleted = "C", offenderSuspectedOfUsing = new[] { "A" }, biasMotivations = new[] { "88" }, locationType = "20", weapons = new[] { new { code = "40" } } } } },
            offenders = new object[] { new { @ref = "s1", personRef = "p2" } },
            victims = new object[] { new { @ref = "vi1", personRef = "p1", details = new { victimType = "I", offenseCodes = new[] { "13B" }, injuries = new[] { "M" } }, relationships = new[] { new { offenderRef = "s1", code } } } },
            familyViolence,
            // What follows from the entries is listed; nothing of the family violence section ever is.
            filledAnswers = new object[]
            {
                new { answer = "24", @ref = "vi1", value = "13B", kind = "FromEntries" }, new { answer = "35", @ref = "vi1", value = "01" + code, kind = "FromEntries" },
                new { answer = "25", @ref = "vi1", value = "I", kind = "FromEntries" }, new { answer = "33", @ref = "vi1", value = "M", kind = "FromEntries" },
                new { answer = "offense", @ref = "o1", value = "13B", kind = "FromEntries" }, new { answer = "7", @ref = "o1", value = "C", kind = "FromType" },
                new { answer = "13", @ref = "o1", value = "40", kind = "FromEntries" },
            },
        };
        object Section(string personRef, Guid role, string noticeGivenAt = "2026-11-20T15:10:00") => new
        {
            answer = "Yes", childrenPresent = false, deadlyWeapon = false,
            victims = new[] { new { personRef, roleId = role, noticeGivenAt = new { at = noticeGivenAt }, breathingImpeded = false, injury = "Visible" } },
        };

        // The section's victim is a person of the request in a role the request gives them, and never a suspect.
        var notTheirs = await Problem.ReadAsync(await client.PostAsync(Route, Request(Section("p1", scene.Suspect))), HttpStatusCode.BadRequest);
        Assert.True(notTheirs.GetProperty("errors").TryGetProperty("FamilyViolence", out _), notTheirs.GetRawText());
        await RefusedAsync(await client.PostAsync(Route, Request(Section("p2", scene.Suspect))), "familyViolence", scene.Agency, before);
        // An answer of the section that is refused takes the whole report with it: a notice given before the incident.
        await RefusedAsync(await client.PostAsync(Route, Request(Section("p1", scene.Victim, "2026-11-19T08:00:00"))), "familyViolence", scene.Agency, before with { Outbox = (await RowsAsync(scene.Agency)).Outbox });
        // A relationship the report does not take is the victim's own refusal, after the number was taken and with nothing saved.
        await RefusedAsync(await client.PostAsync(Route, Request(Section("p1", scene.Victim), code: "ZZ")), "victims[0]", scene.Agency, before with { Outbox = (await RowsAsync(scene.Agency)).Outbox });

        var started = await ReadAsync(await client.PostAsync(Route, Request(Section("p1", scene.Victim))), HttpStatusCode.Created);

        var id = started.GetProperty("incidentId").GetGuid();
        var incident = await StoredAsync(id);
        var offender = Assert.Single(incident.Offenders);
        var victim = Assert.Single(incident.Victims);
        Assert.Equal((1, "01SE"), (offender.SequenceNumber, victim.Relationships));
        Assert.NotEqual(victim.NameId, offender.NameId);
        Assert.Equal(["13", "24", "25", "33", "35", "7", "offense"], incident.FilledAnswers.Select(a => a.Answer).Order(StringComparer.Ordinal));
        var section = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/family-violence"), HttpStatusCode.OK);
        Assert.Equal("Yes", section.GetProperty("answer").GetString());
        var row = Assert.Single(section.GetProperty("victims").EnumerateArray());
        Assert.Equal(("Visible", "2026-11-20T15:10:00"), (row.GetProperty("injury").GetString(), row.GetProperty("noticeGivenAt").GetProperty("at").GetString()));
        Assert.Equal(before.Sections + 1, (await RowsAsync(scene.Agency)).Sections);

        // The victim's type follows only to one that may link the name the victim has, as the victim's own save (1.13, D17).
        var path = $"/api/v1/incidents/{id}/filled-answers/follow";
        object Follow(string value) => new { answers = new object[] { new { answer = "24", entryId = victim.Id, value = (string?)null }, new { answer = "25", entryId = victim.Id, value } } };
        foreach (var (type, why) in new[] { ("B", IncidentNibrsSupport.OrganizationVictimMessage), ("S", IncidentNibrsSupport.VictimLinksNoNameMessage) })
        {
            var refused = await client.PostAsync(path, Follow(type));
            Assert.True((int)refused.StatusCode is >= 400 and < 500, await refused.Content.ReadAsStringAsync());
            Assert.Contains(why, JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }
        Assert.Equal(("I", "13B"), ((await StoredAsync(id)).Victims.Single().VictimType, (await StoredAsync(id)).Victims.Single().OffenseCodes));
        await ReadAsync(await client.PostAsync(path, Follow("L")), HttpStatusCode.OK);
        Assert.Equal(("L", string.Empty), ((await StoredAsync(id)).Victims.Single().VictimType, (await StoredAsync(id)).Victims.Single().OffenseCodes));
    }

    /// <summary>
    /// The body the vehicle burglary page sends (<c>web/src/features/incidents/entry</c>: <c>toStartRequest</c> with
    /// <c>crimeState</c>), key for key: an item with no number and a value alone, both offenses when both kinds were
    /// taken, a bias answer not given yet, an empty list of offenders beside the unknown one, and every row the page lists.
    /// A row the server refused would lose the officer the whole report at the save.
    /// </summary>
    [Fact]
    public async Task The_vehicle_burglary_pages_own_request_is_saved_and_every_answer_it_lists_is_listed()
    {
        var scene = await SceneAsync();
        var reporting = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.NameInvolvementRole, "ReportingParty", "Reporting Party / Complainant");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        object Details(string code, bool identifiable = false, string? make = null) => new
        {
            propertyDescriptionCode = code, isIdentifiable = identifiable, articleTypeCode = (string?)null, make, model = (string?)null,
            serialNumberState = "Unknown", serialNumber = (string?)null, ownerAppliedNumber = (string?)null, color = (string?)null,
            size = (string?)null, description = (string?)null, gunTypeCode = (string?)null, gunMakeCode = (string?)null,
            caliber = (string?)null, barrelLength = (decimal?)null, finish = (string?)null, importer = (string?)null, vehicleId = (Guid?)null,
        };
        object Item(string @ref, string code, string? make, long? value) => new
        {
            @ref, @new = new { details = Details(code, make: make), reviewedMatchItemIds = (Guid[]?)null, notDuplicateReason = (string?)null },
            roles = new object[] { new { roleId = scene.Stolen, facts = new { value, isValueUnknown = value is null } } },
            differentFromRefs = Array.Empty<string>(),
        };
        object Offense(string code) => new
        {
            @ref = $"offense-{code}", offenseCode = code, propertyLoss = (string?)null,
            details = new { attemptedCompleted = "C", locationType = "18", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = Array.Empty<string>() },
        };
        object Listed(string answer, string? @ref, string value, string kind) => new { answer, @ref, value, kind };
        var request = new
        {
            startKey = Guid.NewGuid(), entryTypeId = (Guid?)null, fromCallId = (Guid?)null, incidentNum = (string?)null, cfsNum = "", localNum = "",
            description = "", reportedOn = (DateTimeOffset?)null, occurredOn = OccurredOn, occurredOnTimeZoneId = "America/Chicago",
            occurredTo = OccurredOn.AddHours(9), place = (object?)null,
            people = new object[]
            {
                new { @ref = "p1", @new = NewPerson(Unique("Rivera"), "Ana", "1988-02-03"), roles = new object[] { new { roleId = scene.Victim }, new { roleId = reporting } }, differentFromRefs = Array.Empty<string>() },
            },
            chargeIds = Array.Empty<Guid>(),
            filledAnswers = new object[]
            {
                Listed("offense", "offense-23F", "23F", "FromEntries"), Listed("7", "offense-23F", "C", "FromEntries"),
                Listed("9", "offense-23F", "18", "FromEntries"), Listed("8", "offense-23F", "N", "Usual"),
                Listed("offense", "offense-23G", "23G", "FromEntries"), Listed("7", "offense-23G", "C", "FromEntries"),
                Listed("9", "offense-23G", "18", "FromEntries"), Listed("8", "offense-23G", "N", "Usual"),
                Listed("24", "victim-p1", "23F,23G", "FromEntries"), Listed("25", "victim-p1", "I", "FromEntries"),
                Listed("36", null, "00", "FromEntries"), Listed("2A", null, "N", "Usual"),
            },
            narrative = (object?)null, notTheSameReportAs = Array.Empty<Guid>(),
            property = new object[] { Item("i1", "07", "Dell", 900), Item("i2", "38", null, null) },
            offenses = new object[] { Offense("23F"), Offense("23G") },
            victims = new object[] { new { @ref = "victim-p1", personRef = "p1", details = new { victimType = "I", offenseCodes = new[] { "23F", "23G" } } } },
            offenders = Array.Empty<object>(), unknownOffender = true, cargoTheft = false,
        };

        var started = await ReadAsync(await client.PostAsync(Route, request), HttpStatusCode.Created);

        var incident = await StoredAsync(started.GetProperty("incidentId").GetGuid());
        Assert.Equal(["23F", "23G"], incident.Offenses.Select(o => o.OffenseCode).Order(StringComparer.Ordinal));
        Assert.All(incident.Offenses, o => Assert.Equal(("C", "18", "N", string.Empty), (o.AttemptedCompleted, o.LocationType, o.OffenderSuspectedOfUsing, o.BiasMotivations ?? string.Empty)));
        Assert.True(Assert.Single(incident.Offenders).IsUnknown);
        Assert.Equal(false, incident.CargoTheft);
        // Every row the page named is on the report's list, as an answer nobody chose; bias is not among them.
        Assert.Equal(12, incident.FilledAnswers.Count);
        Assert.DoesNotContain(incident.FilledAnswers, a => a.Answer == "8A");
        Assert.Equal(2, incident.FilledAnswers.Count(a => a.Kind == FilledAnswerKind.Usual && a.Answer == "8"));
        using var scope = host.Services.CreateScope();
        var items = await scope.ServiceProvider.GetRequiredService<AppDbContext>().PropertyInvolvements.IgnoreQueryFilters().Where(l => l.OwnerId == incident.Id).ToListAsync();
        Assert.Equal([null, 900L], items.Select(i => i.Value).Order());
    }

    /// <summary>
    /// The entry page's item with a serial number (4.13 PR 10a-2): sent as one that can be told apart, it is asked about where an
    /// item on file has the number, and "Use this one" is the same request with the record's id in place of the new item.
    /// </summary>
    [Fact]
    public async Task The_pages_item_with_a_serial_number_is_asked_about_and_the_record_on_file_takes_its_place()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var serial = Serial();
        var onFile = (await ReadAsync(await client.PostAsync("/api/v1/property", Item(serial)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var before = await RowsAsync(scene.Agency);
        var key = Guid.NewGuid();
        var roles = new object[] { new { roleId = scene.Stolen, facts = new { value = 900L, isValueUnknown = false } } };
        // As the page builds it: every field of the details named, the number as the officer typed it, nothing answered yet.
        var typed = new
        {
            @ref = "i1",
            @new = new
            {
                details = new
                {
                    propertyDescriptionCode = "07", isIdentifiable = true, articleTypeCode = (string?)null, make = "Dell", model = (string?)null,
                    serialNumberState = "Known", serialNumber = serial.ToLowerInvariant(), ownerAppliedNumber = (string?)null, color = (string?)null,
                    size = (string?)null, description = (string?)null, gunTypeCode = (string?)null, gunMakeCode = (string?)null,
                    caliber = (string?)null, barrelLength = (decimal?)null, finish = (string?)null, importer = (string?)null, vehicleId = (Guid?)null,
                },
                reviewedMatchItemIds = (Guid[]?)null, notDuplicateReason = (string?)null,
            },
            roles, differentFromRefs = Array.Empty<string>(),
        };
        object Request(object item) => new { startKey = key, description = "A laptop taken from a car", property = new[] { item } };

        var asked = await Problem.ReadAsync(await client.PostAsync(Route, Request(typed)), HttpStatusCode.Conflict);

        Assert.Equal("report.possible-duplicates", Problem.Code(asked));
        var question = Assert.Single(asked.GetProperty("property").EnumerateArray());
        Assert.Equal("i1", question.GetProperty("ref").GetString());
        Assert.Equal(onFile, Assert.Single(question.GetProperty("matches").EnumerateArray()).GetProperty("propertyItemId").GetGuid());
        // The question holds no serial number, however it was typed, and nothing was saved.
        Assert.DoesNotContain(serial, asked.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await RowsAsync(scene.Agency));

        var started = await ReadAsync(
            await client.PostAsync(Route, Request(new { @ref = "i1", propertyItemId = onFile, roles, differentFromRefs = Array.Empty<string>() })),
            HttpStatusCode.Created);

        // No second item: the report is on the record on file, with the value the officer gave.
        var id = started.GetProperty("incidentId").GetGuid();
        var after = await RowsAsync(scene.Agency);
        Assert.Equal((before.Items, before.ItemLinks + 1), (after.Items, after.ItemLinks));
        using var scope = host.Services.CreateScope();
        var link = Assert.Single(await scope.ServiceProvider.GetRequiredService<AppDbContext>().PropertyInvolvements.IgnoreQueryFilters().Where(l => l.OwnerId == id).ToListAsync());
        Assert.Equal((onFile, 900L), (link.PropertyItemId, link.Value));
    }

    [Fact]
    public async Task An_attempt_with_nothing_taken_saves_the_offenses_answer_of_none()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var before = await RowsAsync(scene.Agency);
        object Request(string loss) => new
        {
            startKey = Guid.NewGuid(), description = "Somebody tried the doors of a car", unknownOffender = true,
            offenses = new object[] { new { @ref = "o1", offenseCode = "23F", propertyLoss = loss, details = new { attemptedCompleted = "A", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" }, locationType = "18" } } },
        };

        // An answer that is no type of loss is the offense's own refusal, and nothing of the report is saved.
        var refused = await client.PostAsync(Route, Request("Z"));
        Assert.True((int)refused.StatusCode is >= 400 and < 500, await refused.Content.ReadAsStringAsync());
        Assert.Equal(before, await RowsAsync(scene.Agency) with { Outbox = before.Outbox });

        var started = await ReadAsync(await client.PostAsync(Route, Request("1")), HttpStatusCode.Created);

        var offense = Assert.Single((await StoredAsync(started.GetProperty("incidentId").GetGuid())).Offenses);
        Assert.Equal(("A", "1"), (offense.AttemptedCompleted, offense.PropertyLoss));
    }

    [Fact]
    public async Task The_pages_word_alone_lists_nothing_an_answer_is_listed_only_where_it_may_be_and_the_report_holds_it()
    {
        var scene = await SceneAsync();
        await host.SetAgencySettingAsync(scene.Agency, ConfigurationKeys.NibrsReportsCargoTheft, "No");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var before = await RowsAsync(scene.Agency);
        async Task<Rows> NowAsync() => before with { Outbox = (await RowsAsync(scene.Agency)).Outbox };
        object Request(object answer, bool unknownOffender = true, bool? cargoTheft = null, string code = "23F", Guid[]? chargeIds = null) => new
        {
            startKey = Guid.NewGuid(), description = "Car broken into", occurredOn = OccurredOn, occurredOnTimeZoneId = "America/Chicago",
            place = new { @new = new { streetAddress = $"200 {Unique("Aster")} Ln", city = "Plano" } },
            narrative = new { title = "Narrative", content = "The window was broken." },
            offenses = new object[] { Offense(code) }, chargeIds, unknownOffender, cargoTheft, filledAnswers = new[] { answer },
        };

        // An answer the entry page never fills in, and a kind an answer is never filled in as, are refused by the request's own rules.
        foreach (var never in new object[]
                 {
                     new { answer = "8A", @ref = "o1", value = "88", kind = "FromEntries" },
                     new { answer = "7", @ref = "o1", value = "C", kind = "Chosen" },
                     new { answer = "7", @ref = "o9", value = "C", kind = "FromEntries" },
                 })
        {
            var invalid = await Problem.ReadAsync(await client.PostAsync(Route, Request(never)), HttpStatusCode.BadRequest);
            Assert.Contains("FilledAnswers", invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).Single());
        }
        // A charge is named by its id; a value that names another one is refused, not passed over.
        var charge = Guid.NewGuid();
        var other = await Problem.ReadAsync(await client.PostAsync(Route,
            Request(new { answer = "charge", value = Guid.NewGuid().ToString(), kind = "FromType", chargeId = charge }, chargeIds: [charge])), HttpStatusCode.BadRequest);
        Assert.Contains("chargeId", other.GetProperty("errors").EnumerateObject().Single().Value[0].GetString());
        Assert.Equal(before, await RowsAsync(scene.Agency));

        // The report holds "completed", so "attempted" is not listed as filled in: the whole request is refused, and nothing is saved.
        var differs = await RefusedAsync(await client.PostAsync(Route, Request(new { answer = "7", @ref = "o1", value = "A", kind = "FromEntries" })),
            "filledAnswers[0]", scene.Agency, await NowAsync(), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(Incident.FilledAnswerDiffersCode, Problem.Code(differs));
        // The usual answers: "not suspected of using" only where nobody saw anyone, and only as a usual answer.
        foreach (var (answer, unknown) in new (object, bool)[]
                 {
                     (new { answer = "8", @ref = "o1", value = "N", kind = "Usual" }, false),
                     (new { answer = "8", @ref = "o1", value = "N", kind = "FromEntries" }, true),
                 })
            Assert.Equal(Incident.FilledAnswerNotFillableCode, Problem.Code(await RefusedAsync(
                await client.PostAsync(Route, Request(answer, unknown)), "filledAnswers[0]", scene.Agency, await NowAsync(), HttpStatusCode.UnprocessableEntity)));
        // "Not a cargo theft" only where the agency reports cargo theft: refused before anything is saved or a number is taken.
        var cargo = new { answer = "2A", value = "N", kind = "Usual" };
        Assert.Equal(Incident.FilledAnswerNotFillableCode, Problem.Code(await RefusedAsync(
            await client.PostAsync(Route, Request(cargo, cargoTheft: false)), "filledAnswers[0]", scene.Agency, await NowAsync(), HttpStatusCode.UnprocessableEntity)));

        await host.SetAgencySettingAsync(scene.Agency, ConfigurationKeys.NibrsReportsCargoTheft, "Yes");
        // And only beside an offense that asks it.
        Assert.Equal(Incident.FilledAnswerNotFillableCode, Problem.Code(await RefusedAsync(
            await client.PostAsync(Route, Request(cargo, cargoTheft: false, code: "13B")), "filledAnswers[0]", scene.Agency, await NowAsync(), HttpStatusCode.UnprocessableEntity)));
        var started = await ReadAsync(await client.PostAsync(Route, Request(cargo, cargoTheft: false)), HttpStatusCode.Created);
        var incident = await StoredAsync(started.GetProperty("incidentId").GetGuid());
        Assert.Equal(("2A", incident.Id, "N", FilledAnswerKind.Usual), Assert.Single(incident.FilledAnswers.Select(a => (a.Answer, a.EntryId, a.Value, a.Kind))));
        // The report's own answer is on no entry of the view: the screen finds it by that.
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{incident.Id}/nibrs"), HttpStatusCode.OK);
        Assert.Equal(("2A", null, "Usual"), Assert.Single(ListedIn(nibrs)));

        // Where the agency does not review incident reports there is no submit: opening the report is the officer's check (E14, E23).
        await host.SetAgencySettingAsync(scene.Agency, ConfigurationKeys.ReportApprovalRequired, "None");
        var opened = await client.PostAsync($"/api/v1/incidents/{incident.Id}/open");
        Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync());
        Assert.NotNull((await StoredAsync(incident.Id)).StateAnswersCheckedOnUtc);
    }

    [Fact]
    public async Task An_untouched_answer_follows_a_later_entry_and_the_officers_own_never_does()
    {
        var scene = await SceneAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, scene.Agency);
        using var client = await host.SignedInAsync(officer);
        var started = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, Guid.NewGuid(), NewPerson(Unique("Kowalczyk"), "Ola", "1992-10-11"), Plate())), HttpStatusCode.Created);
        var id = started.GetProperty("incidentId").GetGuid();
        var offense = (await StoredAsync(id)).Offenses.Single();
        var path = $"/api/v1/incidents/{id}/filled-answers/follow";
        object Follow(string answer, string? value) => new { answers = new[] { new { answer, entryId = offense.Id, value } } };
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK);
        var read = Assert.Single(nibrs.GetProperty("offenses").EnumerateArray()).GetProperty("incidentVersion").GetGuid();

        var followed = await ReadAsync(await client.PostAsync(path, Follow("7", "A")), HttpStatusCode.OK);

        var outcome = Assert.Single(followed.GetProperty("answers").EnumerateArray());
        Assert.Equal(("7", "Followed", "A"), (outcome.GetProperty("answer").GetString(), outcome.GetProperty("outcome").GetString(), outcome.GetProperty("value").GetString()));
        var stored = await StoredAsync(id);
        Assert.Equal("A", stored.Offenses.Single().AttemptedCompleted);
        // The listed value went with the answer: it is still one nobody chose.
        Assert.Equal("A", stored.FilledAnswers.Single(a => a.Answer == "7").Value);
        Assert.Equal(followed.GetProperty("version").GetGuid(), stored.ContentVersion);
        // The version it changed the report from, so a form begun from that one may go on from the new one.
        Assert.Equal(read, followed.GetProperty("versionBefore").GetGuid());

        // An editor that was open before still holds the old value: saved, it would be the officer's own though they never touched it.
        var stale = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{id}/nibrs/offenses/{offense.Id}", new
        {
            offenseCode = "23F", expectedVersion = read,
            details = new { attemptedCompleted = "C", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" }, locationType = "20" },
        }), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        var staleLoss = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{id}/nibrs/offenses/{offense.Id}/property-loss",
            new { propertyLoss = "1", expectedVersion = read }), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(staleLoss));
        Assert.Null((await StoredAsync(id)).Offenses.Single().PropertyLoss);
        Assert.Equal(["18", "A"], new[] { (await StoredAsync(id)).Offenses.Single() }.SelectMany(o => new[] { o.LocationType, o.AttemptedCompleted }));

        // The officer answers it themselves; from then on it is theirs, and no later entry changes it.
        var mine = await client.PutAsync($"/api/v1/incidents/{id}/nibrs/offenses/{offense.Id}", new
        {
            offenseCode = "23F", expectedVersion = followed.GetProperty("version").GetGuid(),
            details = new { attemptedCompleted = "C", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" }, locationType = "18" },
        });
        Assert.True(mine.IsSuccessStatusCode, await mine.Content.ReadAsStringAsync());
        var left = await ReadAsync(await client.PostAsync(path, Follow("7", "A")), HttpStatusCode.OK);
        Assert.Equal("NotListed", Assert.Single(left.GetProperty("answers").EnumerateArray()).GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, left.GetProperty("answers")[0].GetProperty("value").ValueKind);
        Assert.Equal("C", (await StoredAsync(id)).Offenses.Single().AttemptedCompleted);

        // An answer that never follows is refused; a reader changes nothing; another agency's report is not there.
        Assert.Equal(Incident.FilledAnswerNotFillableCode, Problem.Code(await Problem.ReadAsync(await client.PostAsync(path, Follow("offense", "240")), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(path, new { answers = Array.Empty<object>() })).StatusCode);
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, scene.Agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync(path, Follow("9", "20"))).StatusCode);
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync(path, Follow("9", "20"))).StatusCode);
        Assert.Equal("18", (await StoredAsync(id)).Offenses.Single().LocationType);
        // Each request is on the trail as a change to the report; a change's row keeps no criteria, so not the answers it named.
        var trail = (await host.AuditRowsForAsync(officer.UserId))
            .Where(r => r.RequestName is not null && r.RequestName.Contains("FollowFilledAnswers", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(trail);
        Assert.All(trail, r => Assert.DoesNotContain("\"value\"", r.Payload ?? string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    private static List<(string Answer, Guid? EntryId, string Kind)> ListedIn(JsonElement nibrs) => nibrs.GetProperty("filledAnswers").GetProperty("answers").EnumerateArray()
        .Select(a => (a.GetProperty("answer").GetString()!, a.GetProperty("entryId").ValueKind == JsonValueKind.Null ? (Guid?)null : a.GetProperty("entryId").GetGuid(), a.GetProperty("kind").GetString()!))
        .OrderBy(a => a.Item1, StringComparer.Ordinal).ToList();

    [Fact]
    public async Task The_nibrs_view_names_what_was_filled_in_and_who_checked_it_by_what_they_did()
    {
        var scene = await SceneAsync();
        var author = await host.CreateUserAsync(RoleNames.Officer, scene.Agency);
        using var client = await host.SignedInAsync(author);
        var started = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, Guid.NewGuid(), NewPerson(Unique("Lindqvist"), "Eva", "1988-02-03"), Plate())), HttpStatusCode.Created);
        var id = started.GetProperty("incidentId").GetGuid();
        var stored = await StoredAsync(id);
        var (offense, victim, offender) = (stored.Offenses.Single().Id, stored.Victims.Single().Id, stored.Offenders.Single().Id);

        // Every row the report lists, by the entry of this view it is on; no value, since the view holds each answer itself.
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK);
        List<(string, Guid?, string)> all =
        [
            ("24", victim, "FromEntries"), ("25", victim, "FromEntries"), ("36", offender, "FromEntries"), ("7", offense, "FromEntries"),
            ("8", offense, "Usual"), ("9", offense, "FromEntries"), ("offense", offense, "FromType"),
        ];
        Assert.Equal(all, ListedIn(nibrs));
        var list = nibrs.GetProperty("filledAnswers");
        Assert.Equal(["answer", "entryId", "kind"], list.GetProperty("answers")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.All(new[] { "checkedOnUtc", "checkedBy", "checkedAs" }, name => Assert.Equal(JsonValueKind.Null, list.GetProperty(name).ValueKind));

        // A reader of the report reads the same list; somebody the report is not shown to reads nothing.
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, scene.Agency));
        Assert.Equal(all, ListedIn(await ReadAsync(await reader.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK)));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/incidents/{id}/nibrs")).StatusCode);

        // The officer's own answer leaves the list.
        var mine = await client.PutAsync($"/api/v1/incidents/{id}/nibrs/offenses/{offense}", new
        {
            offenseCode = "23F",
            details = new { attemptedCompleted = "A", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" }, locationType = "18" },
        });
        Assert.True(mine.IsSuccessStatusCode, await mine.Content.ReadAsStringAsync());
        Assert.Equal(all.Where(a => a.Item1 != "7"), ListedIn(await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK)));

        // Submitted by whoever started it: they checked it, and nobody else is said to have.
        var submitted = await client.PostAsync($"/api/v1/incidents/{id}/review/submit", new { });
        Assert.True(submitted.IsSuccessStatusCode, await submitted.Content.ReadAsStringAsync());
        var after = (await ReadAsync(await reader.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK)).GetProperty("filledAnswers");
        Assert.Equal("Checked", after.GetProperty("checkedAs").GetString());
        Assert.False(string.IsNullOrWhiteSpace(after.GetProperty("checkedBy").GetString()));
        Assert.Equal((await StoredAsync(id)).StateAnswersCheckedOnUtc, after.GetProperty("checkedOnUtc").GetDateTime().ToUniversalTime());
    }

    [Theory]
    [InlineData(true, "Submitted", "Oduya")]
    [InlineData(false, "Opened", "Marchetti")]
    public async Task Somebody_else_who_submits_or_opens_the_report_is_not_said_to_have_checked_it(bool reviews, string checkedAs, string owner)
    {
        var scene = await SceneAsync();
        if (!reviews)
            await host.SetAgencySettingAsync(scene.Agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var started = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, Guid.NewGuid(), NewPerson(Unique(owner), "Kemi", "1979-06-07"), Plate())), HttpStatusCode.Created);
        var id = started.GetProperty("incidentId").GetGuid();
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, scene.Agency));

        var sent = await other.PostAsync($"/api/v1/incidents/{id}/{(reviews ? "review/submit" : "open")}", new { });

        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        var list = (await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK)).GetProperty("filledAnswers");
        Assert.Equal(checkedAs, list.GetProperty("checkedAs").GetString());
        Assert.Equal(7, list.GetProperty("answers").GetArrayLength());
    }

    /// <summary>An account with no name is said to be nobody known: its e-mail address is not told to the report's readers.</summary>
    [Fact]
    public async Task Whoever_checked_it_is_never_named_by_their_e_mail_address()
    {
        var scene = await SceneAsync();
        var author = await host.CreateUserAsync(RoleNames.Officer, scene.Agency);
        using var client = await host.SignedInAsync(author);
        var started = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, Guid.NewGuid(), NewPerson(Unique("Tavares"), "Ines", "1984-05-06"), Plate())), HttpStatusCode.Created);
        var id = started.GetProperty("incidentId").GetGuid();
        var submitted = await client.PostAsync($"/api/v1/incidents/{id}/review/submit", new { });
        Assert.True(submitted.IsSuccessStatusCode, await submitted.Content.ReadAsStringAsync());
        async Task<string?> CheckedByAsync() => (await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"), HttpStatusCode.OK)).GetProperty("filledAnswers").GetProperty("checkedBy").GetString();
        Assert.Equal(author.DisplayName, await CheckedByAsync());

        await host.ClearUserNamesAsync(author.UserId);

        Assert.Equal("Unknown user", await CheckedByAsync());
    }

    /// <summary>
    /// A shoplifting as the Theft page sends it (4.13 PR 10b): a shop not on file is the victim, of the type the officer chose, and
    /// the offense is the one of the kind of theft.
    /// </summary>
    [Fact]
    public async Task A_shoplifting_from_a_new_business_is_saved_with_the_shop_as_its_victim()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var shop = new
        {
            nameType = "Business", lastOrBusinessName = Unique("Corner Market"), primaryPhone = "972-555-0143", isCitizen = false, isUnidentified = false,
            identifiers = Array.Empty<object>(), reviewedMatchNameIds = Array.Empty<Guid>(), notDuplicateReason = (string?)null,
        };
        var request = new
        {
            startKey = Guid.NewGuid(), description = "Shoplifting", occurredOn = OccurredOn, occurredOnTimeZoneId = "America/Chicago",
            people = new object[] { new { @ref = "p1", @new = shop, roles = new object[] { new { roleId = scene.Victim } }, differentFromRefs = Array.Empty<string>() } },
            offenses = new object[]
            {
                new
                {
                    @ref = "offense-23C", offenseCode = "23C", propertyLoss = "1",
                    details = new { attemptedCompleted = "A", locationType = "12", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" } },
                },
            },
            victims = new object[] { new { @ref = "victim-p1", personRef = "p1", details = new { victimType = "B", offenseCodes = new[] { "23C" } } } },
            offenders = Array.Empty<object>(), unknownOffender = true, cargoTheft = (bool?)null,
            filledAnswers = new object[]
            {
                new { answer = "offense", @ref = "offense-23C", value = "23C", kind = "FromEntries" },
                new { answer = "7", @ref = "offense-23C", value = "A", kind = "FromEntries" },
                new { answer = "9", @ref = "offense-23C", value = "12", kind = "FromEntries" },
                new { answer = "14", @ref = "offense-23C", value = "1", kind = "FromEntries" },
                new { answer = "8", @ref = "offense-23C", value = "N", kind = "Usual" },
                new { answer = "24", @ref = "victim-p1", value = "23C", kind = "FromEntries" },
                new { answer = "36", @ref = (string?)null, value = "00", kind = "FromEntries" },
            },
        };

        var started = await ReadAsync(await client.PostAsync(Route, request), HttpStatusCode.Created);

        var incident = await StoredAsync(started.GetProperty("incidentId").GetGuid());
        Assert.Equal(("23C", "A", "12", "1"), Assert.Single(incident.Offenses.Select(o => (o.OffenseCode, o.AttemptedCompleted, o.LocationType, o.PropertyLoss))));
        var victim = Assert.Single(incident.Victims);
        Assert.Equal("B", victim.VictimType);
        Assert.NotNull(victim.NameId);
        // The kind of victim is the officer's answer: only its connection to the offense is on the list.
        Assert.Equal(["24"], incident.FilledAnswers.Where(a => a.EntryId == victim.Id).Select(a => a.Answer));
        Assert.Equal(7, incident.FilledAnswers.Count);
        // The state report's own check has nothing against the victim.
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{incident.Id}/nibrs"), HttpStatusCode.OK);
        Assert.DoesNotContain(nibrs.GetProperty("findings").EnumerateArray(), f => f.GetProperty("segment").GetString() == "Victim");
        Assert.Empty(nibrs.GetProperty("filledChargeIds").EnumerateArray());
    }

    /// <summary>
    /// An item somebody had back already, as the entry page sends it (4.13 PR 10b): stolen, and recovered with its date, which the state
    /// report counts apart (loss 7 and 5, data element 17). Without the date the whole report is refused.
    /// </summary>
    [Fact]
    public async Task An_item_got_back_already_is_on_the_report_as_stolen_and_as_recovered()
    {
        var scene = await SceneAsync();
        var recovered = await host.AddPicklistItemAsync(scene.Agency, PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossRecovered, "Recovered");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var facts = new { value = 45, isValueUnknown = false };
        object Request(string? recoveredOn) => new
        {
            startKey = Guid.NewGuid(), description = "Shoplifting", occurredOn = OccurredOn, occurredOnTimeZoneId = "America/Chicago",
            property = new object[]
            {
                new
                {
                    @ref = "i1", @new = Item(Serial()),
                    roles = new object[] { new { roleId = scene.Stolen, facts }, new { roleId = recovered, involvedOn = recoveredOn, facts } },
                },
            },
            offenses = new object[]
            {
                new
                {
                    @ref = "offense-23C", offenseCode = "23C",
                    details = new { attemptedCompleted = "C", locationType = "12", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" } },
                },
            },
        };

        Assert.False((await client.PostAsync(Route, Request(null))).IsSuccessStatusCode);

        var date = OccurredOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var started = await ReadAsync(await client.PostAsync(Route, Request(date)), HttpStatusCode.Created);
        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{started.GetProperty("incidentId").GetGuid()}/nibrs"), HttpStatusCode.OK);
        var segments = nibrs.GetProperty("property").GetProperty("segments").EnumerateArray().ToDictionary(s => s.GetProperty("lossType").GetString()!);
        Assert.Equal([NibrsCodes.LossRecovered, NibrsCodes.LossStolen], segments.Keys.Order());
        var back = Assert.Single(segments[NibrsCodes.LossRecovered].GetProperty("descriptions").EnumerateArray());
        Assert.StartsWith(date, back.GetProperty("dateRecovered").GetString());
        Assert.DoesNotContain(nibrs.GetProperty("findings").EnumerateArray(), f => f.GetProperty("segment").GetString() == "Property");
    }

    [Fact]
    public async Task A_report_that_was_not_filled_in_names_no_list()
    {
        var scene = await SceneAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, scene.Agency));
        var started = await ReadAsync(await client.PostAsync(Route, VehicleBurglary(scene, Guid.NewGuid(), NewPerson(Unique("Petrov"), "Ivo", "1971-01-09"), Plate(), [])), HttpStatusCode.Created);

        var nibrs = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{started.GetProperty("incidentId").GetGuid()}/nibrs"), HttpStatusCode.OK);

        Assert.Equal(JsonValueKind.Null, nibrs.GetProperty("filledAnswers").ValueKind);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The agency structure through the HTTP API (roadmap 1.3, PR 3) over the real host: units, shifts, personnel and
/// assignments (<c>admin.org</c>, reading units and shifts with <c>config.read</c>), modules limited to units
/// (<c>admin.roles</c>) and moving a record to another unit (the record's write permission). Each test that builds a
/// structure uses an agency of its own, because the tests of a class share one database.
/// </summary>
public sealed class OrganizationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    // Enums travel as numbers.
    private const int Unit = 0;
    private const int Division = 1;
    private const int Member = 0;
    private const int Supervisor = 1;
    private const int Primary = 0;
    private const int Temporary = 1;

    /// <summary>Today in the default agency zone, as the server computes "today" for an agency with no zone set.</summary>
    private static DateOnly Today => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")));

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<Guid> CreateUnitAsync(ApiClient client, string name, Guid? parentId = null, int kind = Unit, string? code = null)
    {
        var response = await client.PostAsync("/api/v1/units", new { name, code, kind, parentId });
        var body = await JsonAsync(response, HttpStatusCode.Created);
        var id = body.GetProperty("id").GetGuid();
        Assert.Null(response.Headers.Location); // units have no read-by-id route; the list is GET /api/v1/units
        return id;
    }

    private static async Task<JsonElement> UnitsAsync(ApiClient client, bool includeInactive = false)
        => await JsonAsync(await client.GetAsync($"/api/v1/units?includeInactive={includeInactive.ToString().ToLowerInvariant()}"));

    private static async Task<Guid> AssignAsync(ApiClient admin, Guid userId, Guid unitId, DateOnly startsOn, DateOnly? endsOn = null,
        int kind = Primary, int position = Member, Guid? shiftId = null)
    {
        var response = await admin.PostAsync($"/api/v1/personnel/{userId}/assignments",
            new { unitId, position, kind, shiftId, startsOn = Date(startsOn), endsOn = endsOn is { } e ? Date(e) : null });
        var body = await JsonAsync(response, HttpStatusCode.Created);
        Assert.Null(response.Headers.Location); // an assignment has no read-by-id route
        return body.GetProperty("id").GetGuid();
    }

    /// <summary>The person's assignments' version, which ending or cancelling one of them needs.</summary>
    private static async Task<long> AssignmentsVersionAsync(ApiClient admin, Guid userId)
        => (await JsonAsync(await admin.GetAsync($"/api/v1/personnel/{userId}/assignments"))).EnumerateArray()
            .Select(a => a.GetProperty("version").GetInt64()).Distinct().Single();

    private static async Task<Guid> CreateIncidentAsync(ApiClient client)
    {
        var response = await client.PostAsync("/api/v1/incidents", new { description = "Theft from a vehicle" });
        return (await JsonAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    private async Task<(Guid Agency, ApiClient Admin)> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        return (agency, await host.SignedInAsync(admin));
    }

    [Fact]
    public async Task Admin_BuildsTheStructure_MovesDeactivatesAndReactivatesAUnit()
    {
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;

        var patrol = await CreateUnitAsync(admin, "Patrol", kind: Division, code: "PD");
        var squad = await CreateUnitAsync(admin, "Squad A", patrol);

        var units = (await UnitsAsync(admin)).EnumerateArray().ToList();
        Assert.Equal([patrol, squad], units.Select(u => u.GetProperty("id").GetGuid()));
        Assert.Equal(Division, units[0].GetProperty("kind").GetInt32());
        Assert.Equal("PD", units[0].GetProperty("code").GetString());
        Assert.Equal(1, units[1].GetProperty("depth").GetInt32());
        Assert.Equal(patrol, units[1].GetProperty("parentId").GetGuid());
        var version = units[1].GetProperty("version").GetInt64();

        // A move to the top: every field is sent, parentId null.
        var moved = await JsonAsync(await admin.PutAsync($"/api/v1/units/{squad}",
            new { name = "Squad A", code = (string?)null, kind = Unit, typeLabel = "Squad", parentId = (Guid?)null, expectedVersion = version }));
        Assert.True(moved.GetProperty("version").GetInt64() > version);
        var squadNow = (await UnitsAsync(admin)).EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == squad);
        Assert.Equal((0, JsonValueKind.Null, "Squad"),
            (squadNow.GetProperty("depth").GetInt32(), squadNow.GetProperty("parentId").ValueKind, squadNow.GetProperty("typeLabel").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/units/{squad}/deactivate")).StatusCode);
        Assert.Equal([patrol], (await UnitsAsync(admin)).EnumerateArray().Select(u => u.GetProperty("id").GetGuid()));
        var all = (await UnitsAsync(admin, includeInactive: true)).EnumerateArray().ToList();
        Assert.False(all.Single(u => u.GetProperty("id").GetGuid() == squad).GetProperty("isActive").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/units/{squad}/reactivate")).StatusCode);
        Assert.Equal(2, (await UnitsAsync(admin)).GetArrayLength());

        // Officers see the structure (pickers use it); another agency does not.
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officerClient = await host.SignedInAsync(officer);
        Assert.Equal(2, (await UnitsAsync(officerClient)).GetArrayLength());
        var outsider = await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid());
        using var outsiderClient = await host.SignedInAsync(outsider);
        Assert.Equal(0, (await UnitsAsync(outsiderClient, includeInactive: true)).GetArrayLength());
    }

    [Fact]
    public async Task RefusedChanges_Are422WithTheDomainsCode()
    {
        var (_, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var patrol = await CreateUnitAsync(admin, "Patrol");
        var squad = await CreateUnitAsync(admin, "Squad A", patrol);

        var taken = await Problem.ReadAsync(await admin.PostAsync("/api/v1/units", new { name = "squad a", kind = Unit, parentId = patrol }), (HttpStatusCode)422);
        Assert.Equal("unit.name-taken", Problem.Code(taken));

        // The kind decides division scope, so it is never assumed.
        var noKind = await Problem.ReadAsync(await admin.PostAsync("/api/v1/units", new { name = "Squad C", parentId = patrol }), HttpStatusCode.BadRequest);
        Assert.True(noKind.GetProperty("errors").TryGetProperty("kind", out _), noKind.GetRawText());

        var children = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/units/{patrol}/deactivate"), (HttpStatusCode)422);
        Assert.Equal("unit.active-children", Problem.Code(children));

        var version = (await UnitsAsync(admin)).EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == patrol).GetProperty("version").GetInt64();
        var cycle = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/units/{patrol}",
            new { name = "Patrol", kind = Unit, parentId = squad, expectedVersion = version }), (HttpStatusCode)422);
        Assert.Equal("unit.cycle", Problem.Code(cycle));

        var stale = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/units/{patrol}",
            new { name = "Patrol Bureau", kind = Unit, parentId = (Guid?)null, expectedVersion = version + 5 }), (HttpStatusCode)422);
        Assert.Equal("refused", Problem.Code(stale));
    }

    [Fact]
    public async Task InvalidBodies_Are400WithTheValidatorsFieldNames()
    {
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var unit = await CreateUnitAsync(admin, "Patrol");
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);

        async Task FieldAsync(HttpResponseMessage response, string field)
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"No error for {field}: {problem}");
        }

        await FieldAsync(await admin.PostAsync("/api/v1/units", new { name = "", kind = Unit }), "Name");
        await FieldAsync(await admin.PostAsync("/api/v1/units", new { name = "Patrol B", kind = 7 }), "Kind");
        await FieldAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Odd", startsAt = "06:00:00", endsAt = "06:00:00" }), "EndsAt");
        await FieldAsync(await admin.PostAsync($"/api/v1/personnel/{officer.UserId}/assignments",
            new { unitId = unit, position = Member, kind = Primary, startsOn = Date(Today), endsOn = Date(Today.AddDays(-1)) }), "EndsOn");
        // A date or time left out would otherwise bind as 0001-01-01 or midnight and be taken as given.
        await FieldAsync(await admin.PostAsync($"/api/v1/personnel/{officer.UserId}/assignments",
            new { unitId = unit, position = Member, kind = Primary }), "startsOn");
        await FieldAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Odd", startsAt = "06:00:00" }), "endsAt");
        // A time that is not a time of day is a field error, not an unreadable body (QA).
        await FieldAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Odd", startsAt = "25:00", endsAt = "06:00" }), "startsAt");
        await FieldAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Odd", startsAt = "06:00", endsAt = "six" }), "endsAt");
        await FieldAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}/units", new { limited = true, expectedVersion = 0 }), "UnitIds");
        await FieldAsync(await admin.PutAsync($"/api/v1/records/vehicles/{Guid.NewGuid()}/owning-unit", new { unitId = unit }), "RecordType");
        await FieldAsync(await admin.PutAsync($"/api/v1/records/incidents/{Guid.NewGuid()}/owning-unit", new { unitId = Guid.Empty }), "UnitId");
        await FieldAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Administration}/units",
            new { limited = true, unitIds = new[] { unit }, expectedVersion = 0 }), "ModuleKey");

        // A body that does not bind is a bad request, not a server error.
        var notADate = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/assignments/{Guid.NewGuid()}/end", new { endsOn = "tomorrow" }),
            HttpStatusCode.BadRequest);
        Assert.Equal("bad-request", Problem.Code(notADate));
    }

    [Fact]
    public async Task UnknownAndForeignRecords_Are404_WithNothingOfTheRecord()
    {
        var (_, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var (_, other) = await NewAgencyAsync();
        using var otherScope = other;
        var theirs = await CreateUnitAsync(other, "Their patrol");
        var outsiderOfficer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        var random = Guid.NewGuid();

        foreach (var response in new[]
                 {
                     await admin.PutAsync($"/api/v1/units/{theirs}", new { name = "Mine", kind = Unit, expectedVersion = 1 }),
                     await admin.PostAsync($"/api/v1/units/{theirs}/deactivate"),
                     await admin.PostAsync($"/api/v1/units/{random}/reactivate"),
                     await admin.GetAsync($"/api/v1/units/{theirs}/members"),
                     await admin.PutAsync($"/api/v1/shifts/{random}", new { name = "Days", startsAt = "06:00:00", endsAt = "14:00:00", expectedVersion = 1 }),
                     await admin.PostAsync($"/api/v1/shifts/{random}/deactivate"),
                     await admin.PostAsync($"/api/v1/personnel/{outsiderOfficer.UserId}/assignments",
                         new { unitId = theirs, position = Member, kind = Primary, startsOn = Date(Today) }),
                     await admin.PostAsync($"/api/v1/assignments/{random}/end", new { endsOn = Date(Today), expectedVersion = 1 }),
                     await admin.DeleteAsync($"/api/v1/assignments/{random}?expectedVersion=1"),
                     await admin.PutAsync($"/api/v1/records/incidents/{random}/owning-unit", new { unitId = theirs }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain("Their patrol", problem.ToString());
        }
    }

    [Theory]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    public async Task ARoleWithoutAdminOrg_Gets403_ButMayReadUnitsAndShifts(string role)
    {
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var unit = await CreateUnitAsync(admin, "Patrol");
        var shift = (await JsonAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Days", startsAt = "06:00:00", endsAt = "14:00:00" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var assignment = await AssignAsync(admin, officer.UserId, unit, Today.AddDays(5));
        var user = await host.CreateUserAsync(role, agency);
        using var client = await host.SignedInAsync(user);

        foreach (var response in new[]
                 {
                     await client.PostAsync("/api/v1/units", new { name = "Vice", kind = Unit }),
                     await client.PutAsync($"/api/v1/units/{unit}", new { name = "Mine", kind = Unit, expectedVersion = 1 }),
                     await client.PostAsync($"/api/v1/units/{unit}/deactivate"),
                     await client.PostAsync($"/api/v1/units/{unit}/reactivate"),
                     await client.PostAsync("/api/v1/units/defaults"),
                     await client.GetAsync($"/api/v1/units/{unit}/members"),
                     await client.PostAsync("/api/v1/shifts", new { name = "Nights", startsAt = "22:00:00", endsAt = "06:00:00" }),
                     await client.PutAsync($"/api/v1/shifts/{shift}", new { name = "Nights", startsAt = "22:00:00", endsAt = "06:00:00", expectedVersion = 1 }),
                     await client.PostAsync($"/api/v1/shifts/{shift}/deactivate"),
                     await client.PostAsync($"/api/v1/shifts/{shift}/reactivate"),
                     await client.GetAsync("/api/v1/personnel"),
                     await client.GetAsync($"/api/v1/personnel/{officer.UserId}/assignments"),
                     await client.PostAsync($"/api/v1/personnel/{officer.UserId}/assignments",
                         new { unitId = unit, position = Member, kind = Temporary, startsOn = Date(Today) }),
                     await client.PostAsync($"/api/v1/assignments/{assignment}/end", new { endsOn = Date(Today.AddDays(6)), expectedVersion = 1 }),
                     await client.DeleteAsync($"/api/v1/assignments/{assignment}?expectedVersion=1"),
                     await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}/units", new { limited = true, unitIds = new[] { unit }, expectedVersion = 0 }),
                 })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
        }

        Assert.Equal(1, (await UnitsAsync(client)).GetArrayLength());
        Assert.Equal(1, (await JsonAsync(await client.GetAsync("/api/v1/shifts"))).GetArrayLength());
    }

    [Fact]
    public async Task Unauthenticated_Gets401()
    {
        using var client = host.NewClient();
        foreach (var response in new[]
                 {
                     await client.GetAsync("/api/v1/units"),
                     await client.GetAsync("/api/v1/shifts"),
                     await client.GetAsync("/api/v1/personnel"),
                 })
        {
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
        }
    }

    [Fact]
    public async Task Shifts_AreCreatedListedRetimedDeactivatedAndReactivated()
    {
        var (_, admin) = await NewAgencyAsync();
        using var adminScope = admin;

        var nights = (await JsonAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Nights", startsAt = "22:00:00", endsAt = "06:00:00" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var days = (await JsonAsync(await admin.PostAsync("/api/v1/shifts", new { name = "Days", startsAt = "06:00:00", endsAt = "14:00:00" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var shifts = (await JsonAsync(await admin.GetAsync("/api/v1/shifts"))).EnumerateArray().ToList();
        Assert.Equal([days, nights], shifts.Select(s => s.GetProperty("id").GetGuid()));
        Assert.Equal([false, true], shifts.Select(s => s.GetProperty("crossesMidnight").GetBoolean()));
        Assert.Equal("22:00:00", shifts[1].GetProperty("startsAt").GetString());

        var taken = await Problem.ReadAsync(await admin.PostAsync("/api/v1/shifts", new { name = "days", startsAt = "07:00:00", endsAt = "15:00:00" }),
            (HttpStatusCode)422);
        Assert.Equal("shift.name-taken", Problem.Code(taken));

        var version = shifts[0].GetProperty("version").GetInt64();
        var retimed = await JsonAsync(await admin.PutAsync($"/api/v1/shifts/{days}",
            new { name = "Days", startsAt = "07:00:00", endsAt = "15:00:00", expectedVersion = version }));
        Assert.True(retimed.GetProperty("version").GetInt64() > version);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/shifts/{days}/deactivate")).StatusCode);
        Assert.Equal([nights], (await JsonAsync(await admin.GetAsync("/api/v1/shifts"))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid()));
        Assert.Equal(2, (await JsonAsync(await admin.GetAsync("/api/v1/shifts?includeInactive=true"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/shifts/{days}/reactivate")).StatusCode);
    }

    [Fact]
    public async Task Assignments_AreMadeListedEndedAndCancelled_AndNobodyAssignsThemselves()
    {
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var patrol = await CreateUnitAsync(admin, "Patrol");
        var traffic = await CreateUnitAsync(admin, "Traffic");
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var unassigned = await host.CreateUserAsync(RoleNames.Officer, agency);

        var primary = await AssignAsync(admin, officer.UserId, patrol, Today.AddDays(-3));
        var future = await AssignAsync(admin, officer.UserId, traffic, Today.AddDays(5), Today.AddDays(9), Temporary, Supervisor);

        var overlap = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/personnel/{officer.UserId}/assignments",
            new { unitId = traffic, position = Member, kind = Primary, startsOn = Date(Today) }), (HttpStatusCode)422);
        Assert.Equal("assignment.primary-overlap", Problem.Code(overlap));

        var personnel = (await JsonAsync(await admin.GetAsync("/api/v1/personnel"))).EnumerateArray()
            .ToDictionary(p => p.GetProperty("userId").GetGuid());
        Assert.Equal(patrol, personnel[officer.UserId].GetProperty("primaryUnitId").GetGuid());
        Assert.Equal("Patrol", personnel[officer.UserId].GetProperty("primaryUnitName").GetString());
        Assert.Equal(JsonValueKind.Null, personnel[unassigned.UserId].GetProperty("primaryUnitId").ValueKind);

        var members = (await JsonAsync(await admin.GetAsync($"/api/v1/units/{patrol}/members"))).EnumerateArray().ToList();
        Assert.Equal(officer.UserId, Assert.Single(members).GetProperty("userId").GetGuid());
        var later = (await JsonAsync(await admin.GetAsync($"/api/v1/units/{traffic}/members?on={Date(Today.AddDays(6))}"))).EnumerateArray().ToList();
        Assert.Equal(Supervisor, Assert.Single(later).GetProperty("assignment").GetProperty("position").GetInt32());

        // Cancel the one that has not started; end the current one today. Both stay in the history. Each is refused to whoever
        // read the person's assignments before the last change of them, whichever of them it changed.
        var before = await AssignmentsVersionAsync(admin, officer.UserId);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/v1/assignments/{future}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/assignments/{future}?expectedVersion={before}")).StatusCode);
        foreach (var stale in new[]
                 {
                     await admin.PostAsync($"/api/v1/assignments/{primary}/end", new { endsOn = Date(Today), expectedVersion = before }),
                     await admin.PostAsync($"/api/v1/assignments/{primary}/end", new { endsOn = Date(Today) }),
                     await admin.DeleteAsync($"/api/v1/assignments/{primary}?expectedVersion={before}"),
                 })
            Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));
        var now = await AssignmentsVersionAsync(admin, officer.UserId);
        var started = await Problem.ReadAsync(await admin.DeleteAsync($"/api/v1/assignments/{primary}?expectedVersion={now}"), (HttpStatusCode)422);
        Assert.Equal("assignment.started", Problem.Code(started));
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsync($"/api/v1/assignments/{primary}/end", new { endsOn = Date(Today), expectedVersion = now })).StatusCode);
        // The personnel list says when a person's unit ends.
        var ending = (await JsonAsync(await admin.GetAsync("/api/v1/personnel"))).EnumerateArray()
            .ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("unitEndsOn").GetString());
        Assert.Equal((Date(Today), null), (ending[officer.UserId], ending[unassigned.UserId]));

        var history = (await JsonAsync(await admin.GetAsync($"/api/v1/personnel/{officer.UserId}/assignments"))).EnumerateArray().ToList();
        Assert.Equal([future, primary], history.Select(a => a.GetProperty("id").GetGuid()));
        Assert.True(history[0].GetProperty("isCancelled").GetBoolean());
        Assert.Equal(Date(Today), history[1].GetProperty("endsOn").GetString());

        // Nobody changes their own assignments.
        var me = (await JsonAsync(await admin.GetAsync("/api/v1/auth/me"))).GetProperty("userId").GetGuid();
        var self = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/personnel/{me}/assignments",
            new { unitId = patrol, position = Supervisor, kind = Primary, startsOn = Date(Today) }), HttpStatusCode.Forbidden);
        Assert.Contains("Nobody changes their own assignments", self.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task DefaultUnits_AreSeededOnce()
    {
        var (_, admin) = await NewAgencyAsync();
        using var adminScope = admin;

        Assert.Equal(6, (await JsonAsync(await admin.PostAsync("/api/v1/units/defaults"))).GetProperty("created").GetInt32());
        Assert.Equal(0, (await JsonAsync(await admin.PostAsync("/api/v1/units/defaults"))).GetProperty("created").GetInt32());
        Assert.Contains((await UnitsAsync(admin)).EnumerateArray(), u => u.GetProperty("name").GetString() == "Property Crimes");
    }

    [Fact]
    public async Task OwningUnit_MovesTheRecord_AndIsRefusedWithoutThePermission_ForAnotherAgency_AndWhileLocked()
    {
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var patrol = await CreateUnitAsync(admin, "Patrol");
        var traffic = await CreateUnitAsync(admin, "Traffic");
        var retired = await CreateUnitAsync(admin, "Retired");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/units/{retired}/deactivate")).StatusCode);

        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        await AssignAsync(admin, officer.UserId, patrol, Today.AddDays(-3));
        using var officerClient = await host.SignedInAsync(officer);
        var incident = await CreateIncidentAsync(officerClient);

        // Moving a record is supervisory (records.route, D38): the officer who wrote it may not.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await officerClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = traffic }), HttpStatusCode.Forbidden)));
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        await AssignAsync(admin, supervisor.UserId, patrol, Today.AddDays(-3));
        using var moverClient = await host.SignedInAsync(supervisor);

        Assert.Equal(HttpStatusCode.NoContent,
            (await moverClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = traffic })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await moverClient.PutAsync($"/api/v1/records/Incidents/{incident}/owning-unit", new { unitId = patrol })).StatusCode);

        var inactive = await Problem.ReadAsync(
            await moverClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = retired }), (HttpStatusCode)422);
        Assert.Equal("refused", Problem.Code(inactive));

        // Without records.route (reads only), refused.
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, agency);
        using var dispatcherClient = await host.SignedInAsync(dispatcher);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await dispatcherClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = traffic }), HttpStatusCode.Forbidden)));

        // Another agency's supervisor does not find the record, even naming a unit of their own agency.
        var (otherAgency, otherAdmin) = await NewAgencyAsync();
        using var otherAdminScope = otherAdmin;
        var theirUnit = await CreateUnitAsync(otherAdmin, "Their traffic");
        var outsider = await host.CreateUserAsync(RoleNames.Supervisor, otherAgency);
        using var outsiderClient = await host.SignedInAsync(outsider);
        var notFound = await Problem.ReadAsync(
            await outsiderClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = theirUnit }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(notFound));
        Assert.DoesNotContain("Theft from a vehicle", notFound.ToString());

        // While a colleague has it open, refused with the lock's code.
        var colleague = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var colleagueClient = await host.SignedInAsync(colleague);
        Assert.Equal(HttpStatusCode.NoContent, (await colleagueClient.PostAsync($"/api/v1/incidents/{incident}/lock")).StatusCode);
        var locked = await Problem.ReadAsync(
            await moverClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = traffic }), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(locked));

        Assert.Equal(HttpStatusCode.NoContent, (await colleagueClient.DeleteAsync($"/api/v1/incidents/{incident}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await moverClient.PutAsync($"/api/v1/records/incidents/{incident}/owning-unit", new { unitId = traffic })).StatusCode);
    }

    [Fact]
    public async Task AShiftsTimes_AsTheApiWritesThem_CanBeSentBackUnchanged()
    {
        var (_, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        // A one-digit hour, and a time with a fraction, which is how the API writes a TimeOnly that has one.
        var id = (await JsonAsync(await admin.PostAsync("/api/v1/shifts",
            new { name = "Early", startsAt = "7:00", endsAt = "15:30:00.5000000" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var shift = (await JsonAsync(await admin.GetAsync("/api/v1/shifts"))).EnumerateArray()
            .Single(s => s.GetProperty("id").GetGuid() == id);
        Assert.Equal("07:00:00", shift.GetProperty("startsAt").GetString());
        await JsonAsync(await admin.PutAsync($"/api/v1/shifts/{id}", new
        {
            name = "Early",
            startsAt = shift.GetProperty("startsAt").GetString(),
            endsAt = shift.GetProperty("endsAt").GetString(),
            expectedVersion = shift.GetProperty("version").GetInt64(),
        }));
    }

    [Fact]
    public async Task AModuleLimitedToAUnit_IsRefusedToEveryoneElse_UntilTheLimitIsLifted()
    {
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var patrol = await CreateUnitAsync(admin, "Patrol", kind: Division);
        var squad = await CreateUnitAsync(admin, "Squad A", patrol);
        var inside = await host.CreateUserAsync(RoleNames.Officer, agency);
        var outside = await host.CreateUserAsync(RoleNames.Officer, agency);
        await AssignAsync(admin, inside.UserId, squad, Today.AddDays(-3));
        using var insideClient = await host.SignedInAsync(inside);
        using var outsideClient = await host.SignedInAsync(outside);

        var limited = await JsonAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Incidents}/units",
            new { limited = true, unitIds = new[] { patrol }, expectedVersion = 0 }));
        Assert.Equal(ModuleCatalog.Incidents, limited.GetProperty("key").GetString());
        var version = limited.GetProperty("version").GetInt64();

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await insideClient.GetAsync("/api/v1/incidents")).StatusCode);
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await outsideClient.GetAsync("/api/v1/incidents"), HttpStatusCode.Forbidden)));
            var me = await JsonAsync(await outsideClient.GetAsync("/api/v1/auth/me"));
            var permissions = me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ToList();
            // Limited to units, not switched off: the refusal stays forbidden and the module is not listed as off (1.3).
            Assert.Empty(me.GetProperty("switchedOffModules").EnumerateArray());
            Assert.DoesNotContain(Permissions.IncidentRead, permissions);
            Assert.DoesNotContain(Permissions.CaseRead, permissions); // cases depend on incidents
            Assert.Contains(Permissions.ArrestRead, permissions);

            var modules = (await JsonAsync(await admin.GetAsync("/api/v1/modules"))).EnumerateArray()
                .Single(m => m.GetProperty("key").GetString() == ModuleCatalog.Incidents);
            Assert.Equal(patrol, Assert.Single(modules.GetProperty("limitedToUnitIds").EnumerateArray()).GetGuid());
        }
        finally
        {
            // Lifting it gives incidents and cases back to everyone, so it is asked first (roadmap 1.3R, R10).
            var asked = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Incidents}/units",
                new { limited = false, unitIds = Array.Empty<Guid>(), expectedVersion = version }), (HttpStatusCode)422);
            Assert.Equal("confirmation-required", Problem.Code(asked));
            var lifted = await JsonAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Incidents}/units",
                new { limited = false, unitIds = Array.Empty<Guid>(), expectedVersion = version, confirmRestrictedAccess = true }));
            Assert.True(lifted.GetProperty("version").GetInt64() > version);
        }

        Assert.Equal(HttpStatusCode.OK, (await outsideClient.GetAsync("/api/v1/incidents")).StatusCode);
    }

    [Fact]
    public async Task WhatOpensALimitedModule_Is422_UntilConfirmed_OnEveryStructureRoute()
    {
        // Roadmap 1.3R, R10 (PR 4a): the module's switch, a unit's move, an assignment and a later last day.
        var (agency, admin) = await NewAgencyAsync();
        using var adminScope = admin;
        var investigations = await CreateUnitAsync(admin, "Investigations");
        var squad = await CreateUnitAsync(admin, "Squad A");
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        await JsonAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}/units",
            new { limited = true, unitIds = new[] { investigations }, expectedVersion = 0 }));

        async Task AskedThenDoneAsync(Func<bool, Task<HttpResponseMessage>> send)
        {
            var asked = await Problem.ReadAsync(await send(false), (HttpStatusCode)422);
            Assert.Equal("confirmation-required", Problem.Code(asked));
            Assert.Contains(asked.GetProperty("permissions").EnumerateArray(), p => p.GetString() == Permissions.ArrestRead);
            Assert.Contains(asked.GetProperty("opens").EnumerateArray(), o => o.GetProperty("permission").GetString() == Permissions.ArrestRead
                && o.GetProperty("area").GetString() == "Arrests" && !string.IsNullOrWhiteSpace(o.GetProperty("description").GetString()));
            Assert.True((await send(true)).IsSuccessStatusCode);
        }

        async Task<long> VersionAsync(string route, string idName, string id)
            => (await JsonAsync(await admin.GetAsync(route))).EnumerateArray()
                .Single(x => x.GetProperty(idName).GetString() == id).GetProperty("version").GetInt64();

        await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}",
            new { enabled = false, expectedVersion = await VersionAsync("/api/v1/modules", "key", ModuleCatalog.Arrests) });
        var off = await VersionAsync("/api/v1/modules", "key", ModuleCatalog.Arrests);
        await AskedThenDoneAsync(confirm => admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}",
            new { enabled = true, expectedVersion = off, confirmRestrictedAccess = confirm }));

        var version = await VersionAsync("/api/v1/units", "id", squad.ToString());
        await AskedThenDoneAsync(confirm => admin.PutAsync($"/api/v1/units/{squad}",
            new { name = "Squad A", kind = 0, parentId = investigations, expectedVersion = version, confirmRestrictedAccess = confirm }));

        await AskedThenDoneAsync(confirm => admin.PostAsync($"/api/v1/personnel/{officer.UserId}/assignments",
            new { unitId = squad, position = Member, kind = Primary, startsOn = Date(Today), endsOn = Date(Today.AddDays(3)), confirmRestrictedAccess = confirm }));

        var assignment = (await JsonAsync(await admin.GetAsync($"/api/v1/personnel/{officer.UserId}/assignments")))
            .EnumerateArray().Single().GetProperty("id").GetGuid();
        var read = await AssignmentsVersionAsync(admin, officer.UserId);
        await AskedThenDoneAsync(confirm => admin.PostAsync($"/api/v1/assignments/{assignment}/end",
            new { endsOn = Date(Today.AddDays(30)), expectedVersion = read, confirmRestrictedAccess = confirm }));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheOrganizationRoutes()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var (path, method) in new[]
                 {
                     ("/api/v1/units", "get"), ("/api/v1/units", "post"), ("/api/v1/units/{id}", "put"),
                     ("/api/v1/units/{id}/deactivate", "post"), ("/api/v1/units/{id}/reactivate", "post"),
                     ("/api/v1/units/defaults", "post"), ("/api/v1/units/{id}/members", "get"),
                     ("/api/v1/shifts", "get"), ("/api/v1/shifts", "post"), ("/api/v1/shifts/{id}", "put"),
                     ("/api/v1/shifts/{id}/deactivate", "post"), ("/api/v1/shifts/{id}/reactivate", "post"),
                     ("/api/v1/personnel", "get"), ("/api/v1/personnel/{userId}/assignments", "get"),
                     ("/api/v1/personnel/{userId}/assignments", "post"), ("/api/v1/assignments/{id}/end", "post"),
                     ("/api/v1/assignments/{id}", "delete"), ("/api/v1/modules/{key}/units", "put"),
                     ("/api/v1/records/{type}/{id}/owning-unit", "put"),
                 })
        {
            Assert.True(paths.TryGetProperty(path, out var item), $"{path} is missing");
            Assert.True(item.TryGetProperty(method, out _), $"{method.ToUpperInvariant()} {path} is missing");
        }
    }
}

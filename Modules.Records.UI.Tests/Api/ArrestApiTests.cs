using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Arrests through the HTTP API (roadmap 1.25 slice B): the routes send the requests the arrest pages send, so the
/// lock, the lifecycle, the agency's settings and the permissions are the server's. Times are the time on the clock in
/// a named zone (#134 step 4); the arrestee snapshot's SSN never leaves the server in full.
/// </summary>
public sealed class ArrestApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task AnArrest_IsCreatedEditedUnderItsLock_AndTakenThroughItsLifecycle()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var incidentId = await CreateIncidentAsync(officer);
        var incidentNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}"))).GetProperty("recordNumber").GetInt64();
        var nameId = await CreatePersonAsync(officer);

        var created = await officer.PostAsync("/api/v1/arrests", new
        {
            nameId,
            arrestedAt = "2026-11-20T14:30:00",
            entryTimeZoneId = "America/Chicago",
            incidentRecordNumbers = new[] { incidentNumber },
            primaryIncidentId = incidentId,
        });
        var arrest = await JsonAsync(created, HttpStatusCode.Created);
        var id = arrest.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/arrests/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal("Draft", arrest.GetProperty("status").GetString());
        Assert.Equal("2026-11-20T14:30:00", arrest.GetProperty("arrestedAt").GetString());
        Assert.Equal("CST", arrest.GetProperty("arrestedAtZone").GetString());

        var recordNumber = arrest.GetProperty("recordNumber").GetInt64();
        Assert.Equal(id, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/by-number/{recordNumber}"))).GetProperty("id").GetGuid());

        // Both ends of the incident link.
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/incidents"))).EnumerateArray(),
            link => link.GetProperty("incidentId").GetGuid() == incidentId);
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}/arrests"))).EnumerateArray(),
            a => a.GetProperty("id").GetGuid() == id);

        // The save replaces the fields and links another incident.
        var second = await CreateIncidentAsync(officer);
        var save = new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestNum = "A-77", primaryIncidentId = incidentId, incidentIdsToAdd = new[] { second } };
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        var saved = await JsonAsync(await officer.PutAsync($"/api/v1/arrests/{id}", save));
        Assert.Equal("A-77", saved.GetProperty("arrestNum").GetString());
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/incidents"))).EnumerateArray(),
            link => link.GetProperty("incidentId").GetGuid() == second);

        // Finalize is for an open arrest, as on the page.
        Assert.Equal("arrest.finalize.status", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/arrests/{id}/finalize"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("Open", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"))).GetProperty("status").GetString());

        // Past Draft, only the lock holder saves.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        Assert.StartsWith("record.lock", Problem.Code(await Problem.ReadAsync(await officer.PutAsync($"/api/v1/arrests/{id}", save), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/finalize"));
        Assert.Equal("Closed", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/close"))).GetProperty("status").GetString());
        Assert.Equal("Archived", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/archive"))).GetProperty("status").GetString());

        // An archived arrest takes no more transitions.
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task ArrestedAt_IsTheTimeOnTheClock_AndAnOffsetIsRefused()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);

        // An instant would be moved into the server's zone by the JSON reader: refused, not misread.
        foreach (var instant in new[] { "2026-11-20T14:30:00-06:00", "2026-11-20T20:30:00Z" })
            Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
                await officer.PostAsync("/api/v1/arrests", new { nameId, arrestedAt = instant }), HttpStatusCode.BadRequest)));

        var future = await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss") }), HttpStatusCode.BadRequest);
        Assert.True(future.GetProperty("errors").TryGetProperty("ArrestedAt", out _), future.GetRawText());

        // 01:30 on 1 Nov 2026 happened twice in Chicago: the client says which.
        var twice = await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-01T01:30:00", entryTimeZoneId = "America/Chicago" }), HttpStatusCode.BadRequest);
        Assert.True(twice.GetProperty("errors").TryGetProperty("ArrestedAt", out _), twice.GetRawText());
        var daylight = await JsonAsync(await officer.PostAsync("/api/v1/arrests", new
        {
            nameId, arrestedAt = "2026-11-01T01:30:00", entryTimeZoneId = "America/Chicago", arrestedAtChoice = (int)AmbiguousTimeChoice.Daylight,
        }), HttpStatusCode.Created);
        Assert.Equal("CDT", daylight.GetProperty("arrestedAtZone").GetString());

        // A date alone, with the time of day unknown.
        var dateOnly = await JsonAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-19", arrestedAtTimeUnknown = true }), HttpStatusCode.Created);
        Assert.True(dateOnly.GetProperty("arrestedAtTimeUnknown").GetBoolean());
    }

    [Fact]
    public async Task TheArresteeSnapshotsSsn_IsMasked_AndItsMaskKeepsTheStoredNumber()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var incidentId = await CreateIncidentAsync(officer);
        var id = await CreateArrestAsync(officer, nameId, incidentId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        object Save(string? ssn) => new
        {
            nameId,
            arrestedAt = "2026-11-20T14:30:00",
            primaryIncidentId = incidentId,
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", firstName = "Ada", dateOfBirth = "1988-04-12", socialSecurityNumber = ssn },
        };

        var saved = await JsonAsync(await officer.PutAsync($"/api/v1/arrests/{id}", Save("512-66-7393")));
        Assert.Equal("***-**-7393", saved.GetProperty("atTimeOfName").GetProperty("socialSecurityNumber").GetString());
        Assert.Equal("1988-04-12T00:00:00", saved.GetProperty("atTimeOfName").GetProperty("dateOfBirth").GetString());

        // Every answer that carries the arrest masks it: the list, a read, the incident's arrests.
        foreach (var body in new[]
        {
            await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}")),
            await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}/arrests")),
            await JsonAsync(await officer.GetAsync("/api/v1/arrests?pageSize=200")),
        })
            Assert.DoesNotContain("512-66-7393", body.GetRawText());

        // The mask sent back keeps the stored number; a mask of another number is refused, never stored.
        await JsonAsync(await officer.PutAsync($"/api/v1/arrests/{id}", Save("***-**-7393")));
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));
        var wrongMask = await Problem.ReadAsync(await officer.PutAsync($"/api/v1/arrests/{id}", Save("***-**-0000")), HttpStatusCode.BadRequest);
        Assert.True(wrongMask.GetProperty("errors").TryGetProperty("AtTimeOfName.SocialSecurityNumber", out _), wrongMask.GetRawText());
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));
    }

    [Fact]
    public async Task TheArrestType_IsRequiredWhereTheAgencySaysSo_AndMustBeOneOfItsTypes()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        var onView = await host.AddPicklistItemAsync(agency, PicklistTypes.ArrestType, "OV", "On view");
        var otherAgencysType = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.ArrestType, "WA", "Warrant");

        // Not required yet: a save without a type is fine.
        await JsonAsync(await officer.PutAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }));

        await host.SetPicklistRequiredAsync(agency, PicklistTypes.ArrestType);
        var missing = await Problem.ReadAsync(await officer.PutAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.BadRequest);
        Assert.Equal("Arrest type is required.", missing.GetProperty("errors").GetProperty("ArrestTypeId")[0].GetString());

        await Problem.ReadAsync(await officer.PutAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = otherAgencysType }), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await officer.PutAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", locationId = Guid.NewGuid(), arrestTypeId = onView }), HttpStatusCode.UnprocessableEntity);

        var saved = await JsonAsync(await officer.PutAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = onView }));
        Assert.Equal(onView, saved.GetProperty("arrestTypeId").GetGuid());
    }

    [Fact]
    public async Task AnotherUsersLock_StopsTheSave_TheTransitions_AndTheDelete()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var nameId = await CreatePersonAsync(holder);
        var id = await CreateArrestAsync(holder, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        var save = await Problem.ReadAsync(await supervisor.PutAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.Conflict);
        Assert.Equal(holderAccount.UserId, save.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(save.GetProperty("canTakeOver").GetBoolean());

        foreach (var refused in new[]
        {
            await supervisor.PostAsync($"/api/v1/arrests/{id}/open"),
            await supervisor.DeleteAsync($"/api/v1/arrests/{id}"),
        })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            Assert.Equal("record.locked", Problem.Code(problem));
            Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        }

        Assert.Equal("Draft", (await JsonAsync(await holder.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("status").GetString());

        // Each later step, too: the holder moves the arrest on, the supervisor's attempt is refused at every one.
        async Task RefusedAsync(string transition) => Assert.Equal("record.locked", Problem.Code(await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/arrests/{id}/{transition}"), HttpStatusCode.Conflict)));

        await JsonAsync(await holder.PostAsync($"/api/v1/arrests/{id}/open"));
        await RefusedAsync("finalize");
        await RefusedAsync("close");
        await JsonAsync(await holder.PostAsync($"/api/v1/arrests/{id}/close"));
        await RefusedAsync("archive");
        Assert.Equal("Closed", (await JsonAsync(await holder.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ADeletedArrest_IsGoneFromEveryRouteButRestore()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateArrestAsync(supervisor);

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{id}")).StatusCode);
        foreach (var route in new[] { $"/api/v1/arrests/{id}", $"/api/v1/arrests/{id}/charges", $"/api/v1/arrests/{id}/incidents", $"/api/v1/arrests/{id}/narratives" })
            Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync(route)).StatusCode);

        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/arrests/{id}/restore"));
        Assert.Equal(id, restored.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task AnArrestsNarratives_FreezeWithTheArrest()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateArrestAsync(officer);

        var created = await officer.PostAsync($"/api/v1/arrests/{id}/narratives", new { title = "Arrest narrative", content = "Taken into custody." });
        var narrative = await JsonAsync(created, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/narratives/{narrative.GetProperty("id").GetGuid()}", created.Headers.Location?.OriginalString);
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/narratives"))).EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"));
        await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/close"));

        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{id}/narratives",
            new { title = "Late", content = "After closing." }), HttpStatusCode.UnprocessableEntity);
        Assert.StartsWith("arrest.narrative.", Problem.Code(refused));
    }

    [Fact]
    public async Task AnotherAgencysArrest_IsNotFound_WithNothingOfItInTheAnswer()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("recordNumber").GetInt64();

        foreach (var response in new[]
        {
            await otherAgency.GetAsync($"/api/v1/arrests/{id}"),
            await otherAgency.GetAsync($"/api/v1/arrests/by-number/{recordNumber}"),
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/charges"),
            await otherAgency.PostAsync($"/api/v1/arrests/{id}/lock"),
            await otherAgency.PutAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }),
        })
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{(int)response.StatusCode}: {text}");
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(recordNumber.ToString(), text);
        }

        Assert.DoesNotContain(id.ToString(), (await otherAgency.GetAsync("/api/v1/arrests?pageSize=200")).Content.ReadAsStringAsync().Result,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ARoleWithoutTheArrestPermissions_IsRefused()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not (Permissions.ArrestWrite or Permissions.ArrestRead)).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(limited);

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await limited.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await limited.GetAsync("/api/v1/arrests"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheArrestRoutes_AndTheTimeOnTheClock()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/arrests", "/api/v1/arrests/{id}", "/api/v1/arrests/by-number/{recordNumber}", "/api/v1/arrests/{id}/restore",
            "/api/v1/arrests/{id}/open", "/api/v1/arrests/{id}/finalize", "/api/v1/arrests/{id}/close", "/api/v1/arrests/{id}/archive",
            "/api/v1/arrests/{id}/lock", "/api/v1/arrests/{id}/lock/renew", "/api/v1/arrests/{id}/lock/take-over",
            "/api/v1/arrests/{id}/charges", "/api/v1/arrests/{id}/incidents", "/api/v1/arrests/{id}/narratives", "/api/v1/incidents/{id}/arrests",
        })
            Assert.True(paths.TryGetProperty(path, out _), path);

        var arrestedAt = document.GetProperty("components").GetProperty("schemas").GetProperty("CreateArrestRequest")
            .GetProperty("properties").GetProperty("arrestedAt");
        Assert.False(arrestedAt.TryGetProperty("format", out _), arrestedAt.GetRawText());
        Assert.True(arrestedAt.TryGetProperty("pattern", out _), arrestedAt.GetRawText());
    }
}

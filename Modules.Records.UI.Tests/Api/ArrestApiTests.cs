using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using System.Net;
using Authority.Records.Testing;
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
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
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
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", save));
        Assert.Equal("A-77", saved.GetProperty("arrestNum").GetString());
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/incidents"))).EnumerateArray(),
            link => link.GetProperty("incidentId").GetGuid() == second);

        // Finalize is for an open arrest, as on the page.
        Assert.Equal("arrest.finalize.status", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/arrests/{id}/finalize"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("Open", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"))).GetProperty("status").GetString());

        // Past Draft, only the lock holder saves.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        Assert.StartsWith("record.lock", Problem.Code(await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", save), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        Assert.False((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("isFinalized").GetBoolean());
        Assert.True((await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/finalize"))).GetProperty("isFinalized").GetBoolean());

        // Roadmap 1.4 PR 4c: finalising is a change row of its own, written once; a second finalize changes nothing.
        Assert.True((await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/finalize"))).GetProperty("isFinalized").GetBoolean());
        var finalized = Assert.Single(await host.AuditRowsForAsync(officerAccount.UserId),
            r => r.Category == AuditCategories.Change && r.ActionType == "Finalized");
        Assert.Equal(("Arrest", id, "Arrest finalized."), (finalized.RecordType, finalized.AggregateId, finalized.Message));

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

        // Read in New York, sent back as it was read: the arrest keeps its time and zone, though the agency's is Chicago.
        var newYork = await JsonAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", entryTimeZoneId = "America/New_York" }), HttpStatusCode.Created);
        Assert.Equal("EST", newYork.GetProperty("arrestedAtZone").GetString());
        var id = newYork.GetProperty("id").GetGuid();
        var read = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        var resaved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = read.GetProperty("arrestedAt").GetString(), arrestNum = "NY-1" }));
        Assert.Equal("2026-11-20T14:30:00", resaved.GetProperty("arrestedAt").GetString());
        Assert.Equal("EST", resaved.GetProperty("arrestedAtZone").GetString());

        // Only the published shape: a trailing dot or a space is not a time on the clock.
        foreach (var malformed in new[] { "2026-11-20T14:30:00.", "2026-11-20 14:30:00", " 2026-11-20T14:30:00" })
            Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
                await officer.PostAsync("/api/v1/arrests", new { nameId, arrestedAt = malformed }), HttpStatusCode.BadRequest)));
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

        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save("512-66-7393")));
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
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save("***-**-7393")));
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));
        var wrongMask = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save("***-**-0000")), HttpStatusCode.BadRequest);
        Assert.True(wrongMask.GetProperty("errors").TryGetProperty("AtTimeOfName.SocialSecurityNumber", out _), wrongMask.GetRawText());
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));

        // A mask is not an SSN: a look-alike is refused too.
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save("XXX-XX-7393")), HttpStatusCode.BadRequest);

        // The mask stands for the arrestee it was read with: sent with another person, it keeps nothing.
        var otherPerson = await CreatePersonAsync(officer);
        var switched = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId = otherPerson,
            arrestedAt = "2026-11-20T14:30:00",
            primaryIncidentId = incidentId,
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Other", socialSecurityNumber = "***-**-7393" },
        }), HttpStatusCode.BadRequest);
        Assert.True(switched.GetProperty("errors").TryGetProperty("AtTimeOfName.SocialSecurityNumber", out _), switched.GetRawText());
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));
    }

    [Fact]
    public async Task ANameWithAnSsn_IsMaskedInTheArrestsCreateReadAndTransitionAnswers()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var named = await JsonAsync(await officer.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = $"Masked{Guid.NewGuid():N}", firstName = "Kai", socialSecurityNumber = "512-66-7393",
        }), HttpStatusCode.Created);
        var nameId = named.GetProperty("name").GetProperty("id").GetGuid();

        var created = await JsonAsync(await officer.PostAsync("/api/v1/arrests", new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        foreach (var body in new[]
        {
            created,
            await JsonAsync(await officer.GetAsync($"/api/v1/arrests/by-number/{created.GetProperty("recordNumber").GetInt64()}")),
            await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open")),
        })
        {
            Assert.DoesNotContain("512-66-7393", body.GetRawText());
            Assert.Equal("***-**-7393", body.GetProperty("atTimeOfName").GetProperty("socialSecurityNumber").GetString());
        }
    }

    [Fact]
    public async Task AReadersMaskKeepsTheStoredNumber_AndARoleWithoutArrestReadHoldsNoArrestWrite()
    {
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(writer);
        var created = await JsonAsync(await writer.PostAsync("/api/v1/arrests", new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.Created);
        var id = await host.ArrestIdAsync(created.GetProperty("recordNumber").GetInt64());

        object Save(string ssn) => new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", socialSecurityNumber = ssn },
        };
        Assert.True((await writer.SaveAsync($"/api/v1/arrests/{id}", Save("512-66-7393"))).IsSuccessStatusCode);
        // A reader is shown the mask, and sending it back keeps what is stored.
        Assert.True((await writer.SaveAsync($"/api/v1/arrests/{id}", Save("***-**-7393"))).IsSuccessStatusCode);
        Assert.Equal("512-66-7393", await host.StoredArrestSnapshotSsnAsync(id));

        // D34 (roadmap 1.3 PR 6): a role stored with arrest.write but not arrest.read holds no arrest.write.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.ArrestRead).ToArray());
        using var withoutRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await withoutRead.PostAsync("/api/v1/arrests", new { nameId = await CreatePersonAsync(withoutRead), arrestedAt = "2026-11-20T14:30:00" })).StatusCode);
    }

    [Fact]
    public async Task TheArresteesEthnicity_SavesBesideTheRace_AndIsHeldToTheAgencysList()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var ethnicity = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.Ethnicity, $"E{Guid.NewGuid():N}"[..6], "Not Hispanic or Latino");
        var theirs = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.Ethnicity, $"E{Guid.NewGuid():N}"[..6], "Their ethnicity");
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        object Save(Guid? ethnicityId) => new
        {
            nameId,
            arrestedAt = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", ethnicityId },
        };

        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save(ethnicity)));
        Assert.Equal(ethnicity, saved.GetProperty("atTimeOfName").GetProperty("ethnicityId").GetGuid());

        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save(theirs)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ethnicity, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}")))
            .GetProperty("atTimeOfName").GetProperty("ethnicityId").GetGuid());
    }

    [Fact]
    public async Task TheArresteeSnapshot_IsCheckedAsANameIs()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        object Save(object atTimeOfName) => new { nameId, arrestedAt = "2026-11-20T14:30:00", atTimeOfName };

        foreach (var (snapshot, field) in new (object, string)[]
        {
            (new { nameType = "Robot", lastOrBusinessName = "Okafor" }, "AtTimeOfName.NameType"),
            (new { nameType = "Person", lastOrBusinessName = "Okafor", heightInches = -5 }, "AtTimeOfName.HeightInches"),
            (new { nameType = "Person", lastOrBusinessName = "Okafor", socialSecurityNumber = new string('1', 300) }, "AtTimeOfName.SocialSecurityNumber"),
            (new { nameType = "Person", lastOrBusinessName = new string('a', 251) }, "AtTimeOfName.LastOrBusinessName"),
            (new { nameType = "Person", lastOrBusinessName = "Okafor", dateOfBirth = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd") }, "AtTimeOfName.DateOfBirth"),
        })
        {
            var problem = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save(snapshot)), HttpStatusCode.BadRequest);
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
        }

        // Picklist values and addresses are what the page's pickers offer: the agency's choices, the jurisdiction's locations.
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            Save(new { nameType = "Person", lastOrBusinessName = "Okafor", sexId = Guid.NewGuid() })), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            Save(new { nameType = "Person", lastOrBusinessName = "Okafor", primaryAddress = new { locationId = Guid.NewGuid(), address = "1 Main St" } })),
            HttpStatusCode.UnprocessableEntity);
        var locationId = await CreateLocationAsync(officer);
        var location = await JsonAsync(await officer.GetAsync($"/api/v1/locations/{locationId}"));
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save(new
        {
            nameType = "Person", lastOrBusinessName = "Okafor",
            primaryAddress = new { locationId, locationRecordNumber = location.GetProperty("recordNumber").GetInt64() + 1, address = "1 Main St" },
        })), HttpStatusCode.UnprocessableEntity);
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", Save(new
        {
            nameType = "Person", lastOrBusinessName = "Okafor",
            primaryAddress = new { locationId, locationRecordNumber = location.GetProperty("recordNumber").GetInt64(), address = "1 Main St" },
        })));
        Assert.Equal(locationId, saved.GetProperty("atTimeOfName").GetProperty("primaryAddress").GetProperty("locationId").GetGuid());
    }

    /// <summary>
    /// Usability item 7, "warn, don't block, on drafts": where the agency requires an arrest type, an arrest that is not
    /// final is saved without one (the readiness lists it), finalizing is refused without one, and a final arrest's save
    /// needs one. A type is always one of the agency's own.
    /// </summary>
    [Fact]
    public async Task TheArrestType_TheAgencyRequires_IsAskedForAtFinalize_NotOnTheSaveBefore_AndMustBeOneOfItsTypes()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        var onView = await host.AddPicklistItemAsync(agency, PicklistTypes.ArrestType, "OV", "On view");
        var otherAgencysType = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.ArrestType, "WA", "Warrant");

        // Not required: a save without a type is fine.
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }));

        // Required: a draft and an open arrest that is not final are still saved without one, and the readiness says so.
        await host.SetPicklistRequiredAsync(agency, PicklistTypes.ArrestType);
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }));
        Assert.Equal("Open", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"))).GetProperty("status").GetString());
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }));
        Assert.Contains("ArrestType", (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/readiness")))
            .GetProperty("missing").EnumerateArray().Select(m => m.GetString()));

        // Finalizing and closing ask for it, and the actions say why neither is offered.
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{id}/finalize"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.finalize.type-required", Problem.Code(refused));
        Assert.Equal("arrest.close.type-required", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/arrests/{id}/close"), HttpStatusCode.UnprocessableEntity)));
        var actions = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/actions"));
        Assert.False(actions.GetProperty("finalize").GetProperty("allowed").GetBoolean());
        Assert.Equal("arrest.finalize.type-required", actions.GetProperty("finalize").GetProperty("code").GetString());
        Assert.False(actions.GetProperty("close").GetProperty("allowed").GetBoolean());
        Assert.Equal("arrest.close.type-required", actions.GetProperty("close").GetProperty("code").GetString());
        var stillOpen = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        Assert.False(stillOpen.GetProperty("isFinalized").GetBoolean());
        Assert.Equal("Open", stillOpen.GetProperty("status").GetString());

        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = otherAgencysType }), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", locationId = Guid.NewGuid(), arrestTypeId = onView }), HttpStatusCode.UnprocessableEntity);

        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = onView }));
        Assert.Equal(onView, saved.GetProperty("arrestTypeId").GetGuid());
        Assert.True((await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/finalize"))).GetProperty("isFinalized").GetBoolean());

        // Final: a save can no longer clear the type.
        var missing = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.BadRequest);
        Assert.Equal("Arrest type is required.", missing.GetProperty("errors").GetProperty("ArrestTypeId")[0].GetString());
        Assert.Equal(onView, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("arrestTypeId").GetGuid());
    }

    /// <summary>
    /// 1.25 PR 8: the arrest type and charges come with the create, so a create is one call. Each is held to what the
    /// arrest page's pickers offer: one of the agency's active arrest types, and charges from the agency's own catalog
    /// that are active and in effect on the arrest's date. A refused one creates nothing, links nothing, and takes no
    /// arrest number.
    /// </summary>
    [Fact]
    public async Task ACreate_TakesTheArrestTypeAndCharges_AndCreatesNothingWhenOneIsRefused()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var onView = await host.AddPicklistItemAsync(agency, PicklistTypes.ArrestType, "OV", "On view");
        var otherAgencysType = await host.AddPicklistItemAsync(Guid.NewGuid(), PicklistTypes.ArrestType, "WA", "Warrant");
        var inactiveType = await host.AddPicklistItemAsync(agency, PicklistTypes.ArrestType, "OLD", "Old type", active: false);
        var chargeId = await host.AddChargeAsync(agency);
        var otherAgencysCharge = await host.AddChargeAsync(Guid.NewGuid());
        var inactiveCharge = await host.AddChargeAsync(agency, "Repealed", active: false);
        var endedCharge = await host.AddChargeAsync(agency, "Ended before the arrest");
        await host.SetChargeEffectivePeriodAsync(endedCharge, new DateOnly(2020, 1, 1), new DateOnly(2026, 11, 1));

        var created = await JsonAsync(await officer.PostAsync("/api/v1/arrests", new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = onView, chargeIds = new[] { chargeId },
        }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(onView, created.GetProperty("arrestTypeId").GetGuid());
        Assert.Equal(chargeId, Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/charges"))).EnumerateArray())
            .GetProperty("chargeId").GetGuid());

        foreach (var refused in new object[]
        {
            new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = otherAgencysType },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = inactiveType },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIds = new[] { Guid.NewGuid() } },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIds = new[] { otherAgencysCharge } },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIds = new[] { inactiveCharge } },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIds = new[] { endedCharge } },
            // A good type with a refused charge: nothing is kept of either.
            new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = onView, chargeIds = new[] { chargeId, endedCharge } },
        })
            await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests", refused), HttpStatusCode.UnprocessableEntity);

        // An empty id is refused on the field, as the save refuses it, not dropped.
        var empty = await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests", new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00", arrestTypeId = Guid.Empty, chargeIds = new[] { Guid.Empty },
        }), HttpStatusCode.BadRequest);
        Assert.True(empty.GetProperty("errors").TryGetProperty("ChargeIds", out _), empty.GetRawText());
        Assert.True(empty.GetProperty("errors").TryGetProperty("ArrestTypeId", out _), empty.GetRawText());

        // The charge that ended before the arrest is still linked to an arrest made while it was in effect.
        await JsonAsync(await officer.PostAsync("/api/v1/arrests", new
        {
            nameId, arrestedAt = "2026-10-20T14:30:00", chargeIds = new[] { endedCharge },
        }), HttpStatusCode.Created);

        var listed = (await JsonAsync(await officer.GetAsync("/api/v1/arrests?pageSize=200&sort=num&descending=false"))).GetProperty("items")
            .EnumerateArray().ToList();
        Assert.Equal(2, listed.Count);
        Assert.Equal(id, listed[0].GetProperty("id").GetGuid());
        // The refusals took no number: the second arrest has the number after the first.
        Assert.Equal(Sequence(listed[0]) + 1, Sequence(listed[1]));

        static int Sequence(JsonElement arrest) =>
            int.Parse(System.Text.RegularExpressions.Regex.Match(arrest.GetProperty("arrestNum").GetString()!, @"(\d+)$").Value);
    }

    /// <summary>
    /// 1.25 PR 8: a date-only arrest keeps its date only when its date is corrected (<c>arrestedAtTimeUnknown</c>), and
    /// an arrest answers the instant and the zone its time was entered in.
    /// </summary>
    [Fact]
    public async Task ADateOnlyArrest_StaysDateOnly_WhenItsDateIsCorrected_AndAnswersItsInstantAndZone()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var id = (await JsonAsync(await officer.PostAsync("/api/v1/arrests", new
        {
            nameId, arrestedAt = "2026-11-20", arrestedAtTimeUnknown = true, entryTimeZoneId = "America/Chicago",
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        var corrected = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-19T00:00:00", arrestedAtTimeUnknown = true, entryTimeZoneId = "America/Chicago",
        }));
        Assert.True(corrected.GetProperty("arrestedAtTimeUnknown").GetBoolean());
        Assert.Equal("2026-11-19T00:00:00", corrected.GetProperty("arrestedAt").GetString());
        Assert.Equal("America/Chicago", corrected.GetProperty("arrestedAtTimeZoneId").GetString());
        Assert.Equal(new DateTimeOffset(2026, 11, 19, 6, 0, 0, TimeSpan.Zero), corrected.GetProperty("arrestedAtUtc").GetDateTimeOffset());
        Assert.EndsWith("Z", corrected.GetProperty("arrestedAtUtc").GetString());

        // A time of day sent with the flag is dropped: only the date is known.
        var cut = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-18T21:15:00", arrestedAtTimeUnknown = true, entryTimeZoneId = "America/Chicago",
        }));
        Assert.True(cut.GetProperty("arrestedAtTimeUnknown").GetBoolean());
        Assert.Equal("2026-11-18T00:00:00", cut.GetProperty("arrestedAt").GetString());

        // Left out, as before the field existed: an unchanged date keeps the flag...
        var unchanged = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-18T00:00:00", entryTimeZoneId = "America/Chicago",
        }));
        Assert.True(unchanged.GetProperty("arrestedAtTimeUnknown").GetBoolean());

        // ...and a changed one is a time entered now, so it is known.
        var entered = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-17T00:00:00", entryTimeZoneId = "America/Chicago",
        }));
        Assert.False(entered.GetProperty("arrestedAtTimeUnknown").GetBoolean());

        // Saying the time is known records it as known.
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-17T00:00:00", arrestedAtTimeUnknown = true, entryTimeZoneId = "America/Chicago",
        }));
        var timed = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-19T21:15:00", arrestedAtTimeUnknown = false, entryTimeZoneId = "America/Chicago",
        }));
        Assert.False(timed.GetProperty("arrestedAtTimeUnknown").GetBoolean());
        Assert.Equal("2026-11-19T21:15:00", timed.GetProperty("arrestedAt").GetString());
    }

    /// <summary>1.25 PR 8: an arrest says when its live lock lapses unless renewed, by the agency's lock timeout.</summary>
    [Fact]
    public async Task AnArrest_SaysWhenItsLockLapses()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateArrestAsync(officer);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("lockExpiresAtUtc").ValueKind);

        var before = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        var expires = (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("lockExpiresAtUtc");
        var timeout = TimeSpan.FromSeconds(Modules.Records.Domain.Common.ConfigurationKeys.DefaultLockTimeoutSeconds);
        Assert.EndsWith("Z", expires.GetString());
        Assert.InRange(expires.GetDateTimeOffset(), before + timeout - TimeSpan.FromSeconds(5), DateTimeOffset.UtcNow + timeout + TimeSpan.FromSeconds(5));

        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("lockExpiresAtUtc").ValueKind);

        // A lock left to lapse reads as no lock, with no expiry.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await host.ExpireLockAsync("Arrests", id);
        var lapsed = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        Assert.False(lapsed.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, lapsed.GetProperty("lockExpiresAtUtc").ValueKind);
    }

    /// <summary>
    /// 1.25 PR 8: "Copy current Name" copies the arrestee afresh from the same linked name (<c>refreshAtTimeOfName</c>);
    /// sending the snapshot as well is refused, since the two ask for different things.
    /// </summary>
    [Fact]
    public async Task CopyCurrentName_RefreshesTheSnapshotFromTheSameName()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var lastName = $"Refresh{Guid.NewGuid():N}";
        var nameId = await CreatePersonAsync(officer, lastName);
        var id = await CreateArrestAsync(officer, nameId);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/names/{nameId}", new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Patricia" }));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        var kept = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }));
        Assert.Equal("Pat", kept.GetProperty("atTimeOfName").GetProperty("firstName").GetString());

        var refreshed = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", refreshAtTimeOfName = true }));
        Assert.Equal("Patricia", refreshed.GetProperty("atTimeOfName").GetProperty("firstName").GetString());
        Assert.NotEqual(kept.GetProperty("version").GetGuid(), refreshed.GetProperty("version").GetGuid());

        // Copying again from a name unchanged since the copy changes nothing, so the version stays.
        var again = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", refreshAtTimeOfName = true }));
        Assert.Equal(refreshed.GetProperty("version").GetGuid(), again.GetProperty("version").GetGuid());
        Assert.Equal("Patricia", again.GetProperty("atTimeOfName").GetProperty("firstName").GetString());

        var both = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00", refreshAtTimeOfName = true,
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = lastName },
        }), HttpStatusCode.BadRequest);
        Assert.True(both.GetProperty("errors").TryGetProperty("RefreshAtTimeOfName", out _));
    }

    /// <summary>
    /// 1.25 PR 8 (roadmap 1.3's rule, found by the citations session): linking a name or a location to an arrest needs
    /// its read permission, as linking an incident does, since the create and the save copy the name's details into the
    /// snapshot the arrest shows. Refused as not found; what the arrest already links is kept and saved as before.
    /// </summary>
    [Fact]
    public async Task ARoleThatCannotReadNamesOrLocations_LinksNoneToAnArrest()
    {
        // The agency's roles are set before anyone in it signs in, as the agency's role cache is read once.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not (Permissions.NameRead or Permissions.LocationRead)).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(supervisor);
        var otherName = await CreatePersonAsync(supervisor);
        var locationId = await CreateLocationAsync(supervisor);
        var otherLocation = await CreateLocationAsync(supervisor);
        var id = (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", locationId }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        Assert.Equal("Linked name not found.", (await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        foreach (var refused in new object[]
        {
            new { nameId = otherName, arrestedAt = "2026-11-20T14:30:00", locationId },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", locationId, refreshAtTimeOfName = true },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", locationId = otherLocation },
        })
            await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", refused), HttpStatusCode.UnprocessableEntity);

        // What the arrest already links is kept, and the rest of the arrest saves.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T15:00:00", locationId }));
        Assert.Equal(nameId, saved.GetProperty("nameId").GetGuid());
        Assert.Equal(locationId, saved.GetProperty("locationId").GetGuid());
        Assert.Equal("2026-11-20T15:00:00", saved.GetProperty("arrestedAt").GetString());
    }

    /// <summary>
    /// The citations session's finding (1.25): a role without name.read is not told the name index's name or record
    /// number. The arrest names the person in its own words (its record of them, atTimeOfName), without the snapshot's
    /// record number either, and the list's suspect filter searches that name, not the index's, which letter by letter
    /// would tell what the answer withholds. A reader of names gets the index's.
    /// </summary>
    [Fact]
    public async Task ARoleThatCannotReadNames_IsShownAndSearchesTheArrestsOwnRecordOfThePerson()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.NameRead).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var tag = Guid.NewGuid().ToString("N")[..12];
        var nameId = await CreatePersonAsync(supervisor, $"Index{tag}");
        var id = await CreateArrestAsync(supervisor, nameId);
        await JsonAsync(await supervisor.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = $"Recorded{tag}", firstName = "Pat" },
        }));

        var listed = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/arrests?suspectContains=Recorded{tag}"))).GetProperty("items").EnumerateArray());
        foreach (var arrest in new[] { await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}")), listed })
        {
            Assert.Equal(nameId, arrest.GetProperty("nameId").GetGuid());
            Assert.Equal($"Recorded{tag}, Pat", arrest.GetProperty("suspectName").GetString());
            Assert.Equal(JsonValueKind.Null, arrest.GetProperty("nameRecordNumber").ValueKind);
            Assert.Equal(JsonValueKind.Null, arrest.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);
        }
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/arrests?suspectContains=Index{tag}"))).GetProperty("items").EnumerateArray());

        // The officer's own save answers alike.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T15:00:00" }));
        Assert.Equal($"Recorded{tag}, Pat", saved.GetProperty("suspectName").GetString());
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("nameRecordNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);

        var full = await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests/{id}"));
        Assert.Equal($"Index{tag}, Pat", full.GetProperty("suspectName").GetString());
        Assert.Equal(JsonValueKind.Number, full.GetProperty("nameRecordNumber").ValueKind);
        Assert.Equal(JsonValueKind.Number, full.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);
        Assert.Single((await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests?suspectContains=Index{tag}"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests?suspectContains=Recorded{tag}"))).GetProperty("items").EnumerateArray());

        // The sort follows the name each reader is shown: a second arrest whose index name sorts first and whose own
        // record of the person sorts last.
        var otherName = await CreatePersonAsync(supervisor, $"Aaa{tag}");
        var other = await CreateArrestAsync(supervisor, otherName);
        await JsonAsync(await supervisor.SaveAsync($"/api/v1/arrests/{other}", new
        {
            nameId = otherName, arrestedAt = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = $"Zzz{tag}", firstName = "Pat" },
        }));
        static async Task<Guid[]> Sorted(ApiClient client, string tag) =>
            (await JsonAsync(await client.GetAsync($"/api/v1/arrests?suspectContains={tag}&sort=suspect&descending=false")))
                .GetProperty("items").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal([id, other], await Sorted(officer, tag));
        Assert.Equal([other, id], await Sorted(supervisor, tag));

        // An arrest with no record of the person yet (an older or imported one) gets none from such a reader's save:
        // it would be the index's details.
        await host.RemoveArrestSnapshotAsync(other);
        var bare = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{other}", new { nameId = otherName, arrestedAt = "2026-11-20T15:00:00" }));
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("atTimeOfName").ValueKind);
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("suspectName").ValueKind);
        Assert.Equal(otherName, bare.GetProperty("nameId").GetGuid());
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests/{other}"))).GetProperty("atTimeOfName").ValueKind);
    }

    /// <summary>
    /// 1.25 PR 8 (found by the citations session): names are shared by the jurisdiction's agencies and picklist items
    /// are not, so "Copy current Name" may fill the snapshot with another agency's item, or one since switched off. The
    /// save keeps a value the linked name holds, as it keeps one the snapshot holds; any other must be one of the
    /// agency's active items. An address's record number is checked with its location, and is refused without one.
    /// </summary>
    [Fact]
    public async Task TheSnapshot_KeepsTheLinkedNamesOwnValues_AndChecksAnAddressWithItsRecordNumber()
    {
        var agencyA = Guid.NewGuid();
        var agencyB = Guid.NewGuid();
        // In agency A, officers cannot read names (set before anyone there signs in: the role cache is read once).
        await host.SetAgencyRolePermissionsAsync(agencyA, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.NameRead).ToArray());
        using var officerA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyA));
        using var cannotReadNames = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyA));
        using var officerB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyB));
        var lastName = $"Shared{Guid.NewGuid():N}";
        var nameId = await CreatePersonAsync(officerB, lastName);
        var id = await CreateArrestAsync(officerA, nameId);

        // Agency B describes the person afterwards, with its own items and its own address.
        var bSex = await host.AddPicklistItemAsync(agencyB, PicklistTypes.Sex, "F", "Female (B)");
        var bOtherSex = await host.AddPicklistItemAsync(agencyB, PicklistTypes.Sex, "M", "Male (B)");
        var home = await CreateLocationAsync(officerB);
        var homeNumber = (await JsonAsync(await officerB.GetAsync($"/api/v1/locations/{home}"))).GetProperty("recordNumber").GetInt64();
        Assert.Equal(HttpStatusCode.NoContent, (await officerB.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        await JsonAsync(await officerB.SaveAsync($"/api/v1/names/{nameId}", new
        {
            nameType = "Person", lastOrBusinessName = lastName, firstName = "Pat", sexId = bSex, primaryLocationId = home,
        }));
        Assert.Equal(HttpStatusCode.NoContent, (await officerB.DeleteAsync($"/api/v1/names/{nameId}/lock")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await officerA.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        object Save(Guid? sexId, object? primaryAddress = null) => new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Pat", sexId, primaryAddress },
        };

        // As the page sends it after "Copy current Name": the name's own sex and address, agency B's.
        var copied = await JsonAsync(await officerA.SaveAsync($"/api/v1/arrests/{id}",
            Save(bSex, new { locationId = home, locationRecordNumber = homeNumber })));
        Assert.Equal(bSex, copied.GetProperty("atTimeOfName").GetProperty("sexId").GetGuid());
        Assert.Equal(home, copied.GetProperty("atTimeOfName").GetProperty("primaryAddress").GetProperty("locationId").GetGuid());

        // Another of agency B's items, which the name does not hold, is not agency A's to choose.
        await Problem.ReadAsync(await officerA.SaveAsync($"/api/v1/arrests/{id}", Save(bOtherSex)), HttpStatusCode.UnprocessableEntity);

        // A user who cannot read names gets no such allowance: what the name holds is not theirs to probe for.
        Assert.Equal(HttpStatusCode.NoContent, (await officerA.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await cannotReadNames.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await JsonAsync(await cannotReadNames.SaveAsync($"/api/v1/arrests/{id}", Save(null)));
        await Problem.ReadAsync(await cannotReadNames.SaveAsync($"/api/v1/arrests/{id}", Save(bSex)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(HttpStatusCode.NoContent, (await cannotReadNames.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officerA.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        // A record number travels with its location: another number for the same location, or one with no location, is refused.
        await Problem.ReadAsync(await officerA.SaveAsync($"/api/v1/arrests/{id}",
            Save(bSex, new { locationId = home, locationRecordNumber = homeNumber + 1000 })), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await officerA.SaveAsync($"/api/v1/arrests/{id}",
            Save(bSex, new { locationRecordNumber = homeNumber })), HttpStatusCode.UnprocessableEntity);
    }

    /// <summary>1.25 PR 8 (D32): a save links a charge from the agency's own catalog only, as the page's charge search offers.</summary>
    [Fact]
    public async Task ASave_LinksOnlyTheAgencysOwnCharges()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        var own = await host.AddChargeAsync(agency);
        var anotherAgencys = await host.AddChargeAsync(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIdsToAdd = new[] { own, anotherAgencys } }), HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/charges"))).EnumerateArray());

        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIdsToAdd = new[] { own } }));
        Assert.Equal(own, Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/charges"))).EnumerateArray())
            .GetProperty("chargeId").GetGuid());

        // A new link is to a charge in effect on the arrest's date, as on create; one already linked stays linked.
        var ended = await host.AddChargeAsync(agency, "Ended before the arrest");
        await host.SetChargeEffectivePeriodAsync(ended, new DateOnly(2020, 1, 1), new DateOnly(2026, 11, 1));
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIdsToAdd = new[] { ended } }), HttpStatusCode.UnprocessableEntity);
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-10-20T14:30:00", chargeIdsToAdd = new[] { ended } }));
        Assert.Equal(2, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/charges"))).GetArrayLength());
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00", chargeIdsToAdd = new[] { ended } }));
    }

    /// <summary>
    /// Post-MVP item 5: the arrest's charges as an ordered list of lines, and the numbers that follow the arrest to court,
    /// recorded after it is closed with no lock. The SID is a token in the audit trail, never the number.
    /// </summary>
    [Fact]
    public async Task AnArrestsChargeLines_AndItsTrackingNumbers_AreSavedAndReadBack()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var nameId = await CreatePersonAsync(supervisor);
        var id = await CreateArrestAsync(supervisor, nameId);
        Guid theft = await host.AddChargeAsync(agency, "Theft"), assault = await host.AddChargeAsync(agency, "Assault");
        var path = $"/api/v1/arrests/{id}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{path}/lock")).StatusCode);

        await JsonAsync(await supervisor.SaveAsync(path, new
        {
            nameId,
            arrestedAt = "2026-11-20T14:30:00",
            charges = new object[] { new { chargeId = theft, counts = 2, offenseDate = "2026-11-02" }, new { chargeId = assault, familyViolence = true } },
        }));
        var lines = (await JsonAsync(await supervisor.GetAsync($"{path}/charges"))).EnumerateArray().Select(c => c.GetProperty("arrestLine")).ToList();
        Assert.Equal([(1, 2), (2, 1)], lines.Select(l => (l.GetProperty("sequence").GetInt32(), l.GetProperty("counts").GetInt32())));
        Assert.Equal("2026-11-02", lines[0].GetProperty("offenseDate").GetString());
        Assert.True(lines[1].GetProperty("familyViolence").GetBoolean());

        // A line's own problem is named on the line.
        var bad = await Problem.ReadAsync(await supervisor.SaveAsync(path, new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00", charges = new object[] { new { chargeId = theft, offenseDate = "2026-11-21" } },
        }), HttpStatusCode.BadRequest);
        Assert.Contains("Charges[0].OffenseDate", bad.GetRawText());

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"{path}/lock")).StatusCode);
        var empty = await JsonAsync(await supervisor.GetAsync($"{path}/tracking"));
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("version").ValueKind);
        Assert.Equal("TRN", empty.GetProperty("labels").GetProperty("shortStateTrackingNumber").GetString());
        Assert.Equal(0, empty.GetProperty("saidByOthers").GetArrayLength());

        var numbers = new
        {
            bookingNumber = "26-118", stateTrackingNumber = "123-456-789-X", stateIdNumber = "5123456",
            chargeNumbers = new[] { new { lineId = lines[0].GetProperty("lineId").GetGuid(), numbers = new[] { "A001", "A002" } } },
        };
        var saved = await JsonAsync(await supervisor.PutAsync($"{path}/tracking", numbers));
        Assert.Equal(("123456789X", "05123456"), (saved.GetProperty("stateTrackingNumber").GetString(), saved.GetProperty("stateIdNumber").GetString()));

        // Sent again as if the arrest still had none: someone else's numbers are not written over.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(await supervisor.PutAsync($"{path}/tracking", numbers), HttpStatusCode.Conflict)));
        Assert.Equal("arrest.tracking.number", Problem.Code(await Problem.ReadAsync(await supervisor.PutAsync($"{path}/tracking",
            new { expectedVersion = saved.GetProperty("version").GetGuid(), stateTrackingNumber = "1234567890" }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/tracking")).StatusCode);

        var rows = await host.AuditRowsForAsync(account.UserId);
        var change = Assert.Single(rows, r => r.ActionType == "TrackingUpdated");
        Assert.Equal(("Arrest", "Arrest numbers changed: Booking number, State tracking number, State ID number, Charge tracking numbers.", (Guid?)id),
            (change.RecordType, change.Message, change.RestrictedRecordId));
        Assert.Contains(rows, r => r.RequestName == "SaveArrestTrackingCommand" && r.AggregateId == id);
        foreach (var row in rows)
            IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(row), "5123456");
    }

    /// <summary>
    /// Post-MVP item 5: what became of the arrested person, recorded with no lock and read back with the clocks that run from the
    /// arrest, and the list's two filters. The person's country is in no audit row.
    /// </summary>
    [Fact]
    public async Task AnArrestsCustodyRecord_IsSavedAndReadBack_AndTheListFindsWhoIsHeldPastALimit()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var id = await CreateArrestAsync(supervisor);
        var path = $"/api/v1/arrests/{id}/custody";

        var empty = await JsonAsync(await supervisor.GetAsync(path));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, 5),
            (empty.GetProperty("answer").ValueKind, empty.GetProperty("version").ValueKind, empty.GetProperty("answers").GetArrayLength()));

        var record = new { answer = "Jail", bookedAt = new { at = "2026-11-20T15:10:00" }, foreignNational = false, affidavitWritten = true };
        var saved = await JsonAsync(await supervisor.PutAsync(path, record));
        Assert.Equal(("Jail", "2026-11-20T15:10:00", "CST"),
            (saved.GetProperty("answer").GetString(), saved.GetProperty("bookedAt").GetProperty("at").GetString(), saved.GetProperty("bookedAt").GetProperty("zone").GetString()));
        Assert.Equal(["magistrate", "release"], saved.GetProperty("clocks").EnumerateArray().Select(c => c.GetProperty("kind").GetString()));
        Assert.All(saved.GetProperty("clocks").EnumerateArray(), c => Assert.Equal("past", c.GetProperty("state").GetString()));

        // Sent again as if nobody had answered: someone else's record is not written over.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(await supervisor.PutAsync(path, record), HttpStatusCode.Conflict)));
        var version = saved.GetProperty("version").GetGuid();
        Assert.Equal("arrest.custody.booked-at", Problem.Code(await Problem.ReadAsync(await supervisor.PutAsync(path,
            new { expectedVersion = version, answer = "Jail", bookedAt = new { at = "2026-11-19T15:10:00" } }), HttpStatusCode.UnprocessableEntity)));
        // A time with an offset is not a time on the record's clock.
        Assert.Equal(HttpStatusCode.BadRequest, (await supervisor.PutAsync(path,
            new { expectedVersion = version, answer = "Jail", bookedAt = new { at = "2026-11-20T15:10:00Z" } })).StatusCode);
        // 1:30 AM on 1 November 2026 came twice: which one is asked for, on its field.
        var twice = await Problem.ReadAsync(await supervisor.PutAsync(path,
            new { expectedVersion = version, answer = "Jail", bookedAt = new { at = "2026-11-01T01:30:00" } }), HttpStatusCode.BadRequest);
        Assert.Contains("BookedAt", twice.GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/custody")).StatusCode);

        foreach (var filter in new[] { "magistrateDue", "pastCustodyLimit" })
            Assert.Equal([id], (await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests?{filter}=true"))).GetProperty("items").EnumerateArray()
                .Select(a => a.GetProperty("id").GetGuid()));

        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Equal("Where the arrested person went: \"Taken to jail\" (before: not recorded). Custody record changed: Booked at, Probable cause affidavit, Nationality and consulate.",
            Assert.Single(rows, r => r.ActionType == "CustodyUpdated").Message);
        var requests = rows.Where(r => r.RequestName == "SaveArrestCustodyCommand" && r.AggregateId == id).ToList();
        Assert.NotEmpty(requests);
        Assert.All(requests, r => Assert.DoesNotContain("foreignNational", r.Payload ?? "", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Post-MVP item 6, PR 1: a juvenile's custody has its own answers, parts and clocks; the list's filter finds the child whose
    /// parent nobody has told, for those who may see a juvenile's records only; and no event or message of the audit log holds a relative's name (its old and new values do).
    /// </summary>
    [Fact]
    public async Task AJuvenilesCustody_HasItsOwnAnswersAndClocks_AndOnlyThoseWhoMaySeeItFindIt()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        var person = await JsonAsync(await supervisor.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = "Fenwright", firstName = "Sam", dateOfBirth = "2012-03-01" }), HttpStatusCode.Created);
        var id = await CreateArrestAsync(supervisor, person.GetProperty("name").GetProperty("id").GetGuid());
        var path = $"/api/v1/arrests/{id}/custody";

        var empty = await JsonAsync(await supervisor.GetAsync(path));
        Assert.Equal((true, 0), (empty.GetProperty("juvenile").GetProperty("applies").GetBoolean(), empty.GetProperty("clocks").GetArrayLength()));
        Assert.DoesNotContain("Jail", empty.GetProperty("answers").EnumerateArray().Select(a => a.GetProperty("code").GetString()));
        Assert.Equal("arrest.custody.answer", Problem.Code(await Problem.ReadAsync(await supervisor.PutAsync(path, new { answer = "Jail" }),
            HttpStatusCode.UnprocessableEntity)));

        async Task<Guid[]> DueAsync(ApiClient client) => [.. (await JsonAsync(await client.GetAsync("/api/v1/arrests?juvenileDue=true"))).GetProperty("items").EnumerateArray()
            .Select(a => a.GetProperty("id").GetGuid())];
        var saved = await JsonAsync(await supervisor.PutAsync(path, new
        {
            answer = "ProcessingOffice",
            juvenile = new { processingInAt = new { at = "2026-11-20T15:10:00" }, parentName = "Quillon Fenwright", parentNote = "Nobody answered at 555-0142." },
        }));
        var parts = saved.GetProperty("juvenile");
        Assert.Equal(("2026-11-20T15:10:00", "Quillon Fenwright"),
            (parts.GetProperty("processingInAt").GetProperty("at").GetString(), parts.GetProperty("parentName").GetString()));
        Assert.Contains("parent-told", parts.GetProperty("clocks").EnumerateArray().Select(c => c.GetProperty("kind").GetString()));
        Assert.Equal([id], await DueAsync(supervisor));
        Assert.Empty(await DueAsync(analyst));

        // A screen that does not know a juvenile's parts sends none: they stay.
        var kept = await JsonAsync(await supervisor.PutAsync(path, new { expectedVersion = saved.GetProperty("version").GetGuid(), answer = "ProcessingOffice", affidavitWritten = true }));
        Assert.Equal("Quillon Fenwright", kept.GetProperty("juvenile").GetProperty("parentName").GetString());
        // And a time that came twice is asked for on its own field.
        var twice = await Problem.ReadAsync(await supervisor.PutAsync(path, new
        {
            expectedVersion = kept.GetProperty("version").GetGuid(),
            answer = "ProcessingOffice",
            juvenile = new { parentToldAt = new { at = "2026-11-01T01:30:00" } },
        }), HttpStatusCode.BadRequest);
        Assert.Contains("Juvenile.ParentToldAt", twice.GetRawText());

        Assert.All(await host.AuditRowsForAsync(account.UserId), r =>
        {
            var row = $"{r.Message} {AuditLogValues.WithoutValues(r.Payload)}";
            Assert.False(r.AggregateId == id && row.Contains("Quillon", StringComparison.Ordinal), row);
            Assert.DoesNotContain("555-0142", row, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// The owner's rule of 26 Nov 2026 (the conductor, from the Arrests (web) review): only a draft arrest is deleted, as
    /// an incident is (<c>incident.delete.not-draft</c>), by any holder of <c>arrest.delete</c>. A
    /// refused delete leaves the arrest as it was; a restore is not restricted.
    /// </summary>
    [Fact]
    public async Task OnlyADraftArrest_IsDeleted()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));

        var draft = $"/api/v1/arrests/{await CreateArrestAsync(supervisor)}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync(draft)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync(draft)).StatusCode);
        var restored = await supervisor.PostAsync($"{draft}/restore");
        Assert.True(restored.IsSuccessStatusCode, await restored.Content.ReadAsStringAsync());

        var path = $"/api/v1/arrests/{await CreateArrestAsync(supervisor)}";
        await JsonAsync(await supervisor.PostAsync($"{path}/open"));
        foreach (var status in new[] { "Open", "Closed" })
        {
            var refused = await Problem.ReadAsync(await supervisor.DeleteAsync(path), HttpStatusCode.UnprocessableEntity);
            Assert.Equal("arrest.delete.not-draft", Problem.Code(refused));
            Assert.Equal(status, (await JsonAsync(await supervisor.GetAsync(path))).GetProperty("status").GetString());
            if (status == "Open")
                await JsonAsync(await supervisor.PostAsync($"{path}/close"));
        }
    }

    /// <summary>
    /// 1.25 PR 8 (the conductor's ruling after QA): an arrest is neither linked to nor unlinked from a voided incident,
    /// which is kept read-only with its reason, nor an archived one, the permanent record. The refusal has codes of its
    /// own (<c>incident.link.voided</c>, <c>incident.link.archived</c>) and names the incident, so a screen can tell it from
    /// a refusal about the arrest (the Arrests (web) review). A save that leaves such a link alone still saves, and a
    /// refused create takes no arrest number.
    /// </summary>
    [Fact]
    public async Task AnArrest_IsNotLinkedToOrUnlinkedFromAVoidedOrArchivedIncident()
    {
        // An agency of its own, so its arrest numbers count only this test's arrests; it opens reports without review.
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        async Task<Guid> OpenedAsync()
        {
            var id = await CreateCompleteIncidentAsync(officer);
            await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"));
            return id;
        }
        var linkedThenVoided = await OpenedAsync();
        var alsoLinkedThenVoided = await OpenedAsync();
        var voided = await OpenedAsync();
        var archived = await OpenedAsync();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{voided}/void", new { reason = "Duplicate report" }));
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{archived}/close"));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{archived}/archive"));
        var archivedNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{archived}"))).GetProperty("recordNumber").GetInt64();

        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        var first = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        // The voided incident becomes the arrest's primary incident first, as the pages set it.
        await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = linkedThenVoided, incidentIdsToAdd = new[] { alsoLinkedThenVoided },
        }));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{linkedThenVoided}/void", new { reason = "Opened for the wrong call" }));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{alsoLinkedThenVoided}/void", new { reason = "Duplicate report" }));

        var numbers = new Dictionary<Guid, long>();
        foreach (var incident in new[] { voided, archived, alsoLinkedThenVoided })
            numbers[incident] = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incident}"))).GetProperty("recordNumber").GetInt64();
        void Names(JsonElement problem, string code, Guid incidentId)
        {
            Assert.Equal(code, Problem.Code(problem));
            Assert.Equal(incidentId, problem.GetProperty("incidentId").GetGuid());
            Assert.Equal(numbers[incidentId], problem.GetProperty("incidentRecordNumber").GetInt64());
        }
        async Task RefusedAsync(object body, string code, Guid incidentId) =>
            Names(await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", body), HttpStatusCode.UnprocessableEntity), code, incidentId);
        await RefusedAsync(new { nameId, arrestedAt = "2026-11-20T14:30:00", incidentIdsToAdd = new[] { voided } }, "incident.link.voided", voided);
        await RefusedAsync(new { nameId, arrestedAt = "2026-11-20T14:30:00", incidentIdsToAdd = new[] { archived } }, "incident.link.archived", archived);
        await RefusedAsync(new { nameId, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = voided }, "incident.link.voided", voided);
        await RefusedAsync(new
        {
            nameId, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = linkedThenVoided, incidentIdsToRemove = new[] { alsoLinkedThenVoided },
        }, "incident.link.voided", alsoLinkedThenVoided);

        // The link it already has stays, and the rest of the arrest saves, as the pages send it: with the stored
        // primary incident, which the save always counts among its links.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T15:00:00", primaryIncidentId = linkedThenVoided }));
        Assert.Equal("2026-11-20T15:00:00", saved.GetProperty("arrestedAt").GetString());
        Assert.Equal(linkedThenVoided, saved.GetProperty("primaryIncidentId").GetGuid());
        Assert.Equal(new[] { linkedThenVoided, alsoLinkedThenVoided }.Order(),
            (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/incidents"))).EnumerateArray().Select(l => l.GetProperty("incidentId").GetGuid()).Order());

        // On create, by id or by record number, refused before the arrest number is taken: the next arrest has the number
        // after this test's first.
        Names(await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = voided }), HttpStatusCode.UnprocessableEntity), "incident.link.voided", voided);
        Names(await Problem.ReadAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", incidentRecordNumbers = new[] { archivedNumber } }), HttpStatusCode.UnprocessableEntity),
            "incident.link.archived", archived);
        var next = await JsonAsync(await officer.PostAsync("/api/v1/arrests", new { nameId, arrestedAt = "2026-11-20T14:30:00" }), HttpStatusCode.Created);
        Assert.Equal(Sequence(first) + 1, Sequence(next));

        static int Sequence(JsonElement arrest) =>
            int.Parse(System.Text.RegularExpressions.Regex.Match(arrest.GetProperty("arrestNum").GetString()!, @"(\d+)$").Value);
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

        var save = await Problem.ReadAsync(await supervisor.SaveAsync($"/api/v1/arrests/{id}",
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

        // Released, the lock no longer stands in anyone's way. A closed arrest cannot be locked again, so finalizing
        // and archiving it ask for no lock, only that nobody else holds one (1.25 PR 6: an archive that asked for the
        // caller's own lock left an arrest whose closer's lock lapsed unarchivable by anyone).
        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        Assert.True((await JsonAsync(await supervisor.PostAsync($"/api/v1/arrests/{id}/finalize"))).GetProperty("isFinalized").GetBoolean());
        Assert.Equal("Archived", (await JsonAsync(await supervisor.PostAsync($"/api/v1/arrests/{id}/archive"))).GetProperty("status").GetString());
    }

    /// <summary>
    /// While a report waits for review (roadmap 1.1), linking an arrest to it changes the report, so the save is refused
    /// from the save itself: a 422 with the freeze's code, and the arrest keeps no link.
    /// </summary>
    [Fact]
    public async Task LinkingAReportAwaitingReview_Is422_AndLinksNothing()
    {
        // A new agency reviews its reports, the default (the shared test agencies open theirs directly).
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var incidentId = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/review/submit", new { }));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        var refused = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", incidentIdsToAdd = new[] { incidentId } }), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("incident.review.pending", Problem.Code(refused));
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/incidents"))).EnumerateArray());
    }

    [Fact]
    public async Task AClosedArrest_IsArchived_AfterItsClosersLockHasLapsed()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateArrestAsync(officer, await CreatePersonAsync(officer));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"));
        await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/close"));

        // Not before it is final: an archived arrest cannot be finalized, and its incidents close only once it is.
        Assert.Equal("arrest.archive.not-final", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/arrests/{id}/archive"), HttpStatusCode.UnprocessableEntity)));
        await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/finalize"));

        // The closer's lock lapses (the agency's lock timeout is past), and a closed arrest cannot be locked again.
        await host.ExpireLockAsync("Arrests", id);
        Assert.NotEqual(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        Assert.Equal("Archived", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/archive"))).GetProperty("status").GetString());
    }

    /// <summary>1G.0 PR 14: where no rule sends arrests the answer is empty, and says that court orders are left out to who is not told of them.</summary>
    [Fact]
    public async Task WhereAnArrestIsSent_IsToldToWhoReadsIt_AndIsEmptyWhereNoRuleSendsOne()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateArrestAsync(officer);

        var sending = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/sending"));

        Assert.Empty(sending.GetProperty("destinations").EnumerateArray());
        Assert.True(sending.GetProperty("courtOrdersLeftOut").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/sending")).StatusCode);
    }

    [Fact]
    public async Task ADeletedArrest_IsGoneFromEveryRouteButRestore()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateArrestAsync(supervisor);

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{id}")).StatusCode);
        foreach (var route in new[] { $"/api/v1/arrests/{id}", $"/api/v1/arrests/{id}/charges", $"/api/v1/arrests/{id}/tracking", $"/api/v1/arrests/{id}/custody", $"/api/v1/arrests/{id}/affidavits", $"/api/v1/arrests/{id}/sending", $"/api/v1/arrests/{id}/incidents", $"/api/v1/arrests/{id}/narratives" })
            Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync(route)).StatusCode);

        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/arrests/{id}/restore"));
        Assert.Equal(id, restored.GetProperty("id").GetGuid());
    }

    /// <summary>
    /// 1.25 PR 8: the deleted arrests are listed so that one can be found to restore, as <c>GET /incidents/deleted</c> lists
    /// incidents: to holders of <c>arrest.delete</c> only (D30), with the list's filters, the arrestee's SSN masked, and
    /// what a restorer needs (the arrest, who it was of, and when and by whom it was deleted). The current list leaves a
    /// deleted arrest out; a restored one moves back to it.
    /// </summary>
    [Fact]
    public async Task TheDeletedArrests_AreListed_ForWhoeverMayRestoreThem()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var last = $"Gone{Guid.NewGuid():N}"[..20];
        // An SSN no other test here gives a name: the duplicate-name check is the jurisdiction's, not the agency's.
        var named = await JsonAsync(await officer.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = last, firstName = "Pat", socialSecurityNumber = "468-21-5937",
        }), HttpStatusCode.Created);
        var nameId = named.GetProperty("name").GetProperty("id").GetGuid();
        var id = await CreateArrestAsync(officer, nameId);
        var kept = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{id}")).StatusCode);

        // An officer holds no arrest.delete: the list is refused, by GET and by POST.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/arrests/deleted")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync("/api/v1/arrests/deleted/search", new { suspectContains = last })).StatusCode);

        var deleted = await JsonAsync(await supervisor.GetAsync("/api/v1/arrests/deleted?pageSize=200"));
        Assert.Equal([id], deleted.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));
        var row = deleted.GetProperty("items")[0];
        Assert.Equal($"{last}, Pat", row.GetProperty("suspectName").GetString());
        Assert.Equal("2026-11-20T14:30:00", row.GetProperty("arrestedAt").GetString());
        Assert.Equal("Draft", row.GetProperty("status").GetString());
        Assert.Equal(supervisorAccount.UserId, row.GetProperty("modifiedBy").GetGuid());
        Assert.Equal("***-**-5937", row.GetProperty("atTimeOfName").GetProperty("socialSecurityNumber").GetString());
        // Not a bare DoesNotContain: the answer holds random ids and timestamps. The last four are the mask's, so not looked for.
        IdentifierLeakAssert.NotInJson(deleted.GetRawText(), "468-21-5937", "468215937");
        var current = await JsonAsync(await supervisor.GetAsync("/api/v1/arrests?pageSize=200"));
        Assert.Equal([kept], current.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));

        // The POST form answers as the GET, with the filters in the body; and a filter that matches nothing narrows both.
        Assert.Equal(
            (await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests/deleted?suspectContains={last}&sort=suspect&status=dra"))).GetRawText(),
            (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search", new { suspectContains = last, sort = "suspect", status = "dra" }))).GetRawText());
        Assert.Equal(id, await OnlyIdAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search",
            new { suspectContains = last, arrestedFrom = "2026-11-20", arrestedTo = "2026-11-20", status = "draft" })));
        foreach (var body in new object[] { new { suspectContains = last, arrestedFrom = "2026-11-21" }, new { suspectContains = last, status = "open" } })
            Assert.Equal(0, (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search", body))).GetProperty("totalCount").GetInt32());

        // Restored, it leaves the deleted list for the current one.
        await JsonAsync(await supervisor.PostAsync($"/api/v1/arrests/{id}/restore"));
        Assert.Equal(0, (await JsonAsync(await supervisor.GetAsync("/api/v1/arrests/deleted"))).GetProperty("totalCount").GetInt32());
        Assert.Contains((await JsonAsync(await supervisor.GetAsync("/api/v1/arrests?pageSize=200"))).GetProperty("items").EnumerateArray(),
            a => a.GetProperty("id").GetGuid() == id);
    }

    /// <summary>
    /// 1.25 PR 8: the deleted list sorts and filters the status by its name, as the list's text column does, though the
    /// arrest stores a number: arrests deleted before only a draft could be (26 November 2026) keep other statuses.
    /// </summary>
    [Fact]
    public async Task TheDeletedList_SortsAndFiltersTheStatusByItsName()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var (draft, open, closed) = (await CreateArrestAsync(supervisor), await CreateArrestAsync(supervisor), await CreateArrestAsync(supervisor));
        foreach (var id in new[] { draft, open, closed })
            Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{id}")).StatusCode);
        await host.SetArrestStatusAsync(open, RecordStatus.Open);
        await host.SetArrestStatusAsync(closed, RecordStatus.Closed);

        async Task<Guid[]> IdsAsync(string query) =>
            (await JsonAsync(await supervisor.GetAsync($"/api/v1/arrests/deleted?{query}"))).GetProperty("items").EnumerateArray()
                .Select(a => a.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal([closed, draft, open], await IdsAsync("sort=status&descending=false"));
        Assert.Equal([open, draft, closed], await IdsAsync("sort=status&descending=true"));
        Assert.Equal([closed], await IdsAsync("status=CLO"));
        Assert.Equal([open], await IdsAsync("status=pen"));
    }

    /// <summary>
    /// 1.25 PR 8 (PR 15's rule): what a person types into the deleted list's suspect filter is typed text
    /// (<c>AuditMask.FreeText</c>), as in the list's: the audit row keeps a name readable, so the trail stays searchable,
    /// but an SSN typed there reaches no row except as its keyed token.
    /// </summary>
    [Fact]
    public async Task TheDeletedListsSuspectFilter_IsTypedText_InTheAuditTrail()
    {
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid());
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        // Letters only: FreeText replaces a run of nine or more digits wherever it stands, so a name holding one would not
        // be kept as typed.
        var last = $"Typed{Letters()}";
        var id = await CreateArrestAsync(supervisor, await CreatePersonAsync(supervisor, last));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{id}")).StatusCode);
        const string ssn = "471-38-2619";
        Assert.Equal(0, await host.AuditRowsContainingAsync(ssn));

        Assert.Equal(id, await OnlyIdAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search", new { suspectContains = last })));
        Assert.Equal(0, (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests/deleted/search", new { suspectContains = ssn })))
            .GetProperty("totalCount").GetInt32());

        var criteria = (await host.AuditRowsForAsync(supervisorAccount.UserId))
            .Where(r => r.RequestName == "GetDeletedArrestsPageQuery")
            .Select(r => JsonDocument.Parse(r.Payload).RootElement.GetProperty("SuspectContains").GetString())
            .ToList();
        Assert.Equal(2, criteria.Count);
        Assert.Contains(last, criteria);
        Assert.Contains(criteria, c => c!.StartsWith("[SSN", StringComparison.Ordinal));
        Assert.Equal(0, await host.AuditRowsContainingAsync(ssn));
        Assert.Equal(0, await host.AuditRowsContainingAsync("471382619"));
    }

    /// <summary>
    /// 1.25 PR 8: the deleted list keeps only the deleted arrests the caller's <c>arrest.delete</c> scope reaches (roadmap
    /// 1.3 PR 5), and only the agency's own. A row withholds what the caller cannot read, as the list's does: without
    /// <c>incident.read</c> its incident, and without <c>name.read</c> the name index's record (the Progress line's rule).
    /// </summary>
    [Fact]
    public async Task TheDeletedList_ReachesOnlyTheCallersScope_AndTheirAgency_AndWithholdsWhatTheyCannotRead()
    {
        // Supervisors whose arrest.delete reaches only their own arrests (set first: an agency's roles are cached on its
        // first request).
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
        [
            .. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.ArrestDelete),
            PermissionScopes.Grant(Permissions.ArrestDelete, PermissionScope.Own),
        ]);
        using var first = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var mine = await CreateArrestAsync(first);
        var theirs = await CreateArrestAsync(second);
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync($"/api/v1/arrests/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await second.DeleteAsync($"/api/v1/arrests/{theirs}")).StatusCode);

        Assert.Equal(mine, await OnlyIdAsync(await first.GetAsync("/api/v1/arrests/deleted")));
        Assert.Equal(theirs, await OnlyIdAsync(await second.PostAsync("/api/v1/arrests/deleted/search", new { })));

        // Another agency's supervisor, who may delete any of their own agency's arrests, lists none of these.
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var elsewhere = await otherAgency.GetAsync("/api/v1/arrests/deleted?pageSize=200");
        var text = await elsewhere.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
        Assert.Equal(0, (await JsonAsync(elsewhere)).GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(mine.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(theirs.ToString(), text, StringComparison.OrdinalIgnoreCase);

        // A supervisor who may read neither incidents nor names: the row's incident is withheld (its id and number), and
        // the arrestee is the arrest's own record of the person, with no record number of the index.
        var limitedAgency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(limitedAgency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p is not (Permissions.IncidentRead or Permissions.NameRead)).ToArray());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, limitedAgency));
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, limitedAgency));
        var last = $"Index{Letters()}";
        var recorded = $"Recorded{Letters()}";
        var linkedName = await CreatePersonAsync(writer, last);
        var linkedIncident = await CreateIncidentAsync(writer);
        var linked = await CreateArrestAsync(writer, linkedName, linkedIncident);

        // The arrest's own record of the person is named apart from the index's name, so the filter shows which it searches.
        Assert.Equal(HttpStatusCode.NoContent, (await writer.PostAsync($"/api/v1/arrests/{linked}/lock")).StatusCode);
        await JsonAsync(await writer.SaveAsync($"/api/v1/arrests/{linked}", new
        {
            nameId = linkedName, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = linkedIncident,
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = recorded, firstName = "Pat" },
        }));
        Assert.Equal(HttpStatusCode.NoContent, (await writer.DeleteAsync($"/api/v1/arrests/{linked}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await limited.DeleteAsync($"/api/v1/arrests/{linked}")).StatusCode);

        var row = Assert.Single((await JsonAsync(await limited.GetAsync("/api/v1/arrests/deleted"))).GetProperty("items").EnumerateArray());
        Assert.Equal(linked, row.GetProperty("id").GetGuid());
        // Its suspect filter searches the name it is shown, never the index's, which it would give away letter by letter.
        Assert.Equal(linked, await OnlyIdAsync(await limited.PostAsync("/api/v1/arrests/deleted/search", new { suspectContains = recorded })));
        Assert.Equal(0, (await JsonAsync(await limited.PostAsync("/api/v1/arrests/deleted/search", new { suspectContains = last })))
            .GetProperty("totalCount").GetInt32());
        foreach (var withheld in new[] { "primaryIncidentId", "primaryIncidentRecordNumber", "primaryIncidentNum", "nameRecordNumber" })
            Assert.Equal(JsonValueKind.Null, row.GetProperty(withheld).ValueKind);
        Assert.Equal($"{recorded}, Pat", row.GetProperty("suspectName").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);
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
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/tracking"),
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/custody"),
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/sending"),
            await otherAgency.PutAsync($"/api/v1/arrests/{id}/custody", new { answer = "Jail" }),
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/readiness"),
            await otherAgency.PostAsync($"/api/v1/arrests/{id}/lock"),
            await otherAgency.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00" }),
        })
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{(int)response.StatusCode}: {text}");
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(recordNumber.ToString(), Problem.WithoutTrace(text));
        }

        foreach (var response in new[]
        {
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/incidents"),
            await otherAgency.GetAsync($"/api/v1/arrests/{id}/narratives"),
            await otherAgency.PostAsync($"/api/v1/arrests/{id}/narratives", new { title = "x", content = "y" }),
            await otherAgency.PostAsync($"/api/v1/arrests/{id}/open"),
            await otherAgency.DeleteAsync($"/api/v1/arrests/{id}"),
            await otherAgency.PostAsync($"/api/v1/arrests/{id}/lock/take-over", new { reason = "Records review" }),
        })
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

        Assert.DoesNotContain(id.ToString(), (await otherAgency.GetAsync("/api/v1/arrests?pageSize=200")).Content.ReadAsStringAsync().Result,
            StringComparison.OrdinalIgnoreCase);

        // Another agency's incident is not linked, by id or by record number, and its arrests are not listed.
        var theirIncident = await CreateIncidentAsync(otherAgency);
        var theirNumber = (await JsonAsync(await otherAgency.GetAsync($"/api/v1/incidents/{theirIncident}"))).GetProperty("recordNumber").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/incidents/{theirIncident}/arrests")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        foreach (var save in new object[]
        {
            new { nameId, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = theirIncident },
            new { nameId, arrestedAt = "2026-11-20T14:30:00", incidentIdsToAdd = new[] { theirIncident } },
        })
            await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", save), HttpStatusCode.UnprocessableEntity);
        var linkedByNumber = await JsonAsync(await officer.PostAsync("/api/v1/arrests",
            new { nameId, arrestedAt = "2026-11-20T14:30:00", incidentRecordNumbers = new[] { theirNumber } }), HttpStatusCode.Created);
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{linkedByNumber.GetProperty("id").GetGuid()}/incidents"))).EnumerateArray());
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/incidents"))).EnumerateArray());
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
    public async Task TheLinkedIncidents_AreWithheld_FromARoleThatCannotReadIncidents()
    {
        // Roadmap 1.3 (QA): an empty list would say the arrest is linked to no incident. It is refused instead, and the
        // primary incident is null, as for an arrest with none.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateArrestAsync(limited);

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await limited.GetAsync($"/api/v1/arrests/{id}/incidents"), HttpStatusCode.Forbidden)));
        var arrest = await JsonAsync(await limited.GetAsync($"/api/v1/arrests/{id}"));
        Assert.Equal(JsonValueKind.Null, arrest.GetProperty("primaryIncidentId").ValueKind);
    }

    [Fact]
    public async Task Readiness_ListsWhatTheRulesInForceRequire_AndIsAuditedAsAViewOfTheArrest()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        var id = await CreateArrestAsync(officer);

        var complete = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/readiness"));
        Assert.True(complete.GetProperty("isComplete").GetBoolean());
        Assert.Empty(complete.GetProperty("missing").EnumerateArray());

        // The agency now requires an arrest type, as the save does: the checklist names it.
        await host.SetPicklistRequiredAsync(agency, PicklistTypes.ArrestType);
        var missing = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/readiness"));
        Assert.False(missing.GetProperty("isComplete").GetBoolean());
        Assert.Equal(["ArrestType"], missing.GetProperty("missing").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal("an arrest type", missing.GetProperty("missingText").GetString());

        var written = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == "GetArrestReadinessQuery").ToList();
        Assert.NotEmpty(written);
        Assert.All(written, r => Assert.Equal(("View", id), (r.Category, r.AggregateId)));

        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/readiness")).StatusCode);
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
            "/api/v1/arrests/{id}/readiness", "/api/v1/arrests/{id}/lock", "/api/v1/arrests/{id}/lock/renew", "/api/v1/arrests/{id}/lock/take-over",
            "/api/v1/arrests/{id}/charges", "/api/v1/arrests/{id}/tracking", "/api/v1/arrests/{id}/custody", "/api/v1/arrests/{id}/affidavits", "/api/v1/arrests/{id}/sending", "/api/v1/arrests/{id}/incidents", "/api/v1/arrests/{id}/narratives", "/api/v1/incidents/{id}/arrests",
        })
            Assert.True(paths.TryGetProperty(path, out _), path);

        var arrestedAt = document.GetProperty("components").GetProperty("schemas").GetProperty("CreateArrestRequest")
            .GetProperty("properties").GetProperty("arrestedAt");
        Assert.False(arrestedAt.TryGetProperty("format", out _), arrestedAt.GetRawText());
        Assert.True(arrestedAt.TryGetProperty("pattern", out _), arrestedAt.GetRawText());
    }

    /// <summary>Sixteen letters, unique to the call: each hex digit of a new GUID as one of a to p.</summary>
    private static string Letters() =>
        string.Concat(Guid.NewGuid().ToString("N")[..16].Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16))));

    private static async Task<Guid> OnlyIdAsync(HttpResponseMessage response) =>
        Assert.Single((await JsonAsync(response)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
}

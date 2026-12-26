using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The vehicle index through the HTTP API (roadmap 1.9 PR 5), end to end over the real host: the vehicle workflow, the
/// VIN warnings and the duplicate check, plates, people and statuses, the refusals, who can see what across agencies and
/// jurisdictions, numbers kept out of URLs and the audit trail, and the vehicles on an incident.
/// </summary>
public sealed class VehicleApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_CreatesLocksSavesReadsBackReleasesListsAndSearches()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var vin = NewVin();
        var plate = NewPlate();
        var model = Unique("Accord");

        var created = await client.PostAsync("/api/v1/vehicles", new
        {
            details = Details(vin, model),
            plate = new { number = plate, stateCode = "TX", fromDate = "2026-01-15" },
        });
        var result = await JsonAsync(created, HttpStatusCode.Created);
        var id = result.GetProperty("id").GetGuid();
        var recordNumber = result.GetProperty("recordNumber").GetInt64();
        Assert.True(recordNumber > 0);
        Assert.Empty(result.GetProperty("crossReferences").EnumerateArray());
        Assert.Equal($"/api/v1/vehicles/{id}", created.Headers.Location?.OriginalString);

        var path = $"/api/v1/vehicles/{id}";
        var first = await JsonAsync(await client.GetAsync(path));
        var version = first.GetProperty("version").GetGuid();
        Assert.Equal(vin, first.GetProperty("vin").GetString());
        var readPlate = Assert.Single(first.GetProperty("plates").EnumerateArray());
        Assert.Equal(plate, readPlate.GetProperty("number").GetString());
        Assert.StartsWith("2026-01-15", readPlate.GetProperty("fromDate").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{path}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{path}/lock/renew")).StatusCode);
        var lockState = await JsonAsync(await client.GetAsync($"{path}/lock"));
        Assert.True(lockState.GetProperty("isLocked").GetBoolean());

        var saved = await JsonAsync(await client.PutAsync(path, new
        {
            details = Details(vin, model) with { PrimaryColorCode = "BLK" },
            expectedVersion = version,
        }));
        Assert.Contains(saved.GetProperty("changedFields").EnumerateArray(), f => f.GetString() == "PrimaryColorCode");

        var readResponse = await client.GetAsync(path);
        Assert.True(readResponse.Headers.CacheControl?.NoStore, "Record responses must not be cached.");
        var read = await JsonAsync(readResponse);
        Assert.Equal("BLK", read.GetProperty("primaryColorCode").GetString());
        Assert.True(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(officer.UserId, read.GetProperty("lockedByUserId").GetGuid());
        Assert.NotEqual(version, read.GetProperty("version").GetGuid());

        // The version the edit began with is stale now.
        var stale = await Problem.ReadAsync(await client.PutAsync(path, new { details = Details(vin, model), expectedVersion = version }),
            HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));

        // A save that sends no version is refused, naming the field (1.25 cleanup B).
        var missing = await Problem.ReadAsync(await client.PutAsync(path, new { details = Details(vin, model) }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));
        Assert.True(missing.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
        Assert.Equal("BLK", (await JsonAsync(await client.GetAsync(path))).GetProperty("primaryColorCode").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{path}/lock")).StatusCode);
        Assert.False((await JsonAsync(await client.GetAsync(path))).GetProperty("isLocked").GetBoolean());

        var byNumber = await JsonAsync(await client.GetAsync($"/api/v1/vehicles/by-number/{recordNumber}"));
        Assert.Equal(id, byNumber.GetProperty("id").GetGuid());

        var page = await JsonAsync(await client.GetAsync($"/api/v1/vehicles?makeCode=HOND&model={Uri.EscapeDataString(model.ToLowerInvariant())}"));
        Assert.Equal(id, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        var byPlate = await JsonAsync(await client.PostAsync("/api/v1/vehicles/search/plate", new { pattern = plate[..5] + "*", stateCode = "TX" }));
        Assert.Contains(byPlate.GetProperty("items").EnumerateArray(), v => v.GetProperty("id").GetGuid() == id);
        var byVin = await JsonAsync(await client.PostAsync("/api/v1/vehicles/search/vin", new { vin = vin[^6..] }));
        Assert.Equal(id, Assert.Single(byVin.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var matches = await JsonAsync(await client.PostAsync("/api/v1/vehicles/matches", new { vin }));
        Assert.Equal(id, Assert.Single(matches.EnumerateArray()).GetProperty("vehicleId").GetGuid());
        Assert.DoesNotContain(vin, matches.GetRawText());

        Assert.Empty((await JsonAsync(await client.GetAsync($"{path}/cross-references"))).EnumerateArray());
        var reports = await JsonAsync(await client.GetAsync($"{path}/reports"));
        Assert.Empty(reports.GetProperty("involvements").EnumerateArray());
        var status = await JsonAsync(await client.GetAsync($"{path}/status"));
        Assert.Empty(status.GetProperty("entries").EnumerateArray());

        // Neither the VIN nor the plate is written in clear in the audit trail.
        Assert.Equal(0, await host.AuditRowsContainingAsync(vin));
        Assert.Equal(0, await host.AuditRowsContainingAsync(plate));
        // Nor the fragments the searches were sent.
        Assert.Equal(0, await host.AuditRowsContainingAsync(plate[..5]));
        Assert.Equal(0, await host.AuditRowsContainingAsync(vin[^6..]));
    }

    [Fact]
    public async Task AVinFailingItsChecks_Is422WithTheCodes_UntilAReasonIsGiven()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var vin = NewVin();
        var wrong = vin[..8] + (vin[8] == '0' ? '1' : '0') + vin[9..];

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/vehicles", new { details = Details(wrong) }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("vehicle.vin-warning", Problem.Code(problem));
        Assert.Equal(VinWarningCodes.CheckDigit, Assert.Single(problem.GetProperty("warnings").EnumerateArray()).GetString());
        Assert.DoesNotContain(wrong, problem.GetRawText());

        var created = await JsonAsync(await client.PostAsync("/api/v1/vehicles", new
        {
            details = Details(wrong),
            vinOverrideReason = "Read off the title as printed",
        }), HttpStatusCode.Created);
        var read = await JsonAsync(await client.GetAsync($"/api/v1/vehicles/{created.GetProperty("id").GetGuid()}"));
        Assert.Contains(read.GetProperty("vinWarnings").EnumerateArray(), w => w.GetString() == VinWarningCodes.CheckDigit);
    }

    [Fact]
    public async Task AVinAlreadyIndexed_Is409Blocked_WithTheVehicle_AndNoNumbers()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var vin = NewVin();
        var existing = await CreateVehicleAsync(client, vin);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/vehicles", new { details = Details(vin) }), HttpStatusCode.Conflict);

        Assert.Equal("vehicle.possible-duplicate", Problem.Code(problem));
        Assert.True(problem.GetProperty("blocked").GetBoolean());
        Assert.True(problem.GetProperty("vinIndexed").GetBoolean());
        Assert.Equal(existing, Assert.Single(problem.GetProperty("matches").EnumerateArray()).GetProperty("vehicleId").GetGuid());
        Assert.DoesNotContain(vin, problem.GetRawText());

        // Blocked: no review or reason gets past it.
        var reviewed = await Problem.ReadAsync(await client.PostAsync("/api/v1/vehicles", new
        {
            details = Details(vin),
            reviewedMatchVehicleIds = new[] { existing },
            notDuplicateReason = "Different car",
        }), HttpStatusCode.Conflict);
        Assert.True(reviewed.GetProperty("blocked").GetBoolean());
    }

    [Fact]
    public async Task ARoleWithoutVehicleRead_HoldsNoVehicleWrite_AndLearnsOfNoMatch()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var vin = NewVin();
        var existing = await CreateVehicleAsync(officer, vin);

        // D34 (roadmap 1.3 PR 6): vehicle.write is held only with vehicle.read.
        var noRead = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noRead, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.VehicleRead).ToArray());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noRead));

        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PostAsync("/api/v1/vehicles", new { details = Details(NewVin()) })).StatusCode);
        var duplicate = await writer.PostAsync("/api/v1/vehicles", new { details = Details(vin) });
        Assert.Equal(HttpStatusCode.Forbidden, duplicate.StatusCode);
        Assert.DoesNotContain(existing.ToString(), await duplicate.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await writer.PostAsync($"/api/v1/vehicles/{existing}/plates", new { number = NewPlate(), stateCode = "TX" })).StatusCode);
    }

    [Fact]
    public async Task Validation_Is400_WithTheFieldNames()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var noDetails = await Problem.ReadAsync(await client.PostAsync("/api/v1/vehicles", new { }), HttpStatusCode.BadRequest);
        Assert.True(noDetails.GetProperty("errors").TryGetProperty("Details", out _));

        var shortPattern = await Problem.ReadAsync(await client.PostAsync("/api/v1/vehicles/search/plate", new { pattern = "AB*" }), HttpStatusCode.BadRequest);
        Assert.True(shortPattern.GetProperty("errors").TryGetProperty("Pattern", out _));

        var bigPage = await Problem.ReadAsync(await client.GetAsync("/api/v1/vehicles?pageSize=100000"), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(bigPage));

        var id = await CreateVehicleAsync(client, NewVin());
        var person = await Problem.ReadAsync(await client.PostAsync($"/api/v1/vehicles/{id}/persons",
            new { nameId = Guid.NewGuid(), role = "Driver", basis = VehiclePersonBases.Registration }), HttpStatusCode.BadRequest);
        Assert.True(person.GetProperty("errors").TryGetProperty("Role", out _));
    }

    [Fact]
    public async Task RolesWithoutTheVehiclePermissions_Are403()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateVehicleAsync(officer, NewVin());

        var noRead = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noRead, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.VehicleRead).ToArray());
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noRead));
        var incident = await CreateIncidentAsync(reader);
        foreach (var refused in new[]
        {
            await reader.GetAsync("/api/v1/vehicles"),
            await reader.GetAsync($"/api/v1/vehicles/{id}"),
            await reader.GetAsync($"/api/v1/vehicles/{id}/cross-references"),
            await reader.GetAsync($"/api/v1/vehicles/{id}/reports"),
            await reader.GetAsync($"/api/v1/vehicles/{id}/status"),
            await reader.PostAsync("/api/v1/vehicles/matches", new { vin = NewVin() }),
            await reader.PostAsync("/api/v1/vehicles/search/vin", new { vin = NewVin() }),
            await reader.PostAsync("/api/v1/vehicles/search/plate", new { pattern = "ABCD" }),
            await reader.GetAsync($"/api/v1/incidents/{incident}/vehicles"),
            await reader.PostAsync($"/api/v1/incidents/{incident}/vehicles", new { vehicleId = id, roleId = Guid.NewGuid() }),
        })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
        }

        // A dispatcher reads vehicles but may not change them; an officer may not delete or remove a status.
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher));
        Assert.Equal(HttpStatusCode.OK, (await dispatcher.GetAsync($"/api/v1/vehicles/{id}")).StatusCode);
        foreach (var refused in new[]
        {
            await dispatcher.PostAsync("/api/v1/vehicles", new { details = Details(NewVin()) }),
            await dispatcher.SaveAsync($"/api/v1/vehicles/{id}", new { details = Details(NewVin()) }),
            await dispatcher.PostAsync($"/api/v1/vehicles/{id}/lock"),
            await dispatcher.PostAsync($"/api/v1/vehicles/{id}/plates", new { number = NewPlate(), stateCode = "TX" }),
            await dispatcher.PostAsync($"/api/v1/vehicles/{id}/lock/take-over", new { reason = "Mine now" }),
            await officer.DeleteAsync($"/api/v1/vehicles/{id}"),
            await officer.SendAsync(HttpMethod.Delete, $"/api/v1/vehicles/{id}/status/{Guid.NewGuid()}", new { reason = "Entered in error" }),
        })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
        }
    }

    [Fact]
    public async Task AnotherAgency_SeesTheIdentifiedVehicle_ButNotItsReportsOrStatuses_AndNotAnUnidentifiedOne()
    {
        var agency = Guid.NewGuid();
        using var clientA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var clientB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        using var outside = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        // Entered from A's report: the vehicle, its plate and its owner each name it as their source.
        var incident = await CreateIncidentAsync(clientA);
        var plate = NewPlate();
        var id = (await JsonAsync(await clientA.PostAsync("/api/v1/vehicles", new
        {
            details = Details(NewVin()),
            plate = new { number = plate, stateCode = "TX", sourceOwnerType = "Incident", sourceOwnerId = incident },
            createdFromOwnerType = "Incident",
            createdFromOwnerId = incident,
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var owner = await CreatePersonAsync(clientA);
        await JsonAsync(await clientA.PostAsync($"/api/v1/vehicles/{id}/persons", new
        {
            nameId = owner, role = VehiclePersonRoles.RegisteredOwner, basis = VehiclePersonBases.Registration,
            sourceOwnerType = "Incident", sourceOwnerId = incident,
        }), HttpStatusCode.Created);
        var seenByA = await JsonAsync(await clientA.GetAsync($"/api/v1/vehicles/{id}"));
        Assert.Equal(incident, seenByA.GetProperty("createdFromOwnerId").GetGuid());
        Assert.Equal(incident, seenByA.GetProperty("plates")[0].GetProperty("sourceOwnerId").GetGuid());
        Assert.Equal(incident, seenByA.GetProperty("personLinks")[0].GetProperty("sourceOwnerId").GetGuid());
        var wrongPlate = (await JsonAsync(await clientA.PostAsync($"/api/v1/vehicles/{id}/plates", new { number = NewPlate(), stateCode = "TX" }),
            HttpStatusCode.Created)).GetProperty("plateId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await clientA.DeleteAsync($"/api/v1/vehicles/{id}/plates/{wrongPlate}")).StatusCode);

        var role = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        await JsonAsync(await clientA.PostAsync($"/api/v1/incidents/{incident}/vehicles", new { vehicleId = id, roleId = role }), HttpStatusCode.Created);
        var towed = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleStatus, VehicleStatusValues.Towed, "Towed");
        await JsonAsync(await clientA.PostAsync($"/api/v1/vehicles/{id}/status",
            new { statusId = towed, effectiveDate = "2026-11-20", remarks = "Towed by Acme Wrecker" }), HttpStatusCode.Created);
        Assert.Single((await JsonAsync(await clientA.GetAsync($"/api/v1/vehicles/{id}/reports"))).GetProperty("involvements").EnumerateArray());

        // Agency B sees the vehicle, its plate and its owner, but not who entered or recorded them, nor A's removed plate.
        var seenByB = await JsonAsync(await clientB.GetAsync($"/api/v1/vehicles/{id}"));
        Assert.False(seenByB.GetProperty("enteredByYourAgency").GetBoolean());
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("createdBy").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("createdAtUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("createdFromOwnerType").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("createdFromOwnerId").ValueKind);
        var plateSeen = Assert.Single(seenByB.GetProperty("plates").EnumerateArray());
        Assert.Equal(plate, plateSeen.GetProperty("number").GetString());
        Assert.Equal(JsonValueKind.Null, plateSeen.GetProperty("recordedByUserId").ValueKind);
        Assert.Equal(JsonValueKind.Null, plateSeen.GetProperty("sourceOwnerType").ValueKind);
        Assert.Equal(JsonValueKind.Null, plateSeen.GetProperty("sourceOwnerId").ValueKind);
        var ownerSeen = Assert.Single(seenByB.GetProperty("personLinks").EnumerateArray());
        Assert.Equal(owner, ownerSeen.GetProperty("nameId").GetGuid());
        Assert.Equal(JsonValueKind.Null, ownerSeen.GetProperty("recordedByUserId").ValueKind);
        Assert.Equal(JsonValueKind.Null, ownerSeen.GetProperty("sourceOwnerType").ValueKind);
        Assert.Equal(JsonValueKind.Null, ownerSeen.GetProperty("sourceOwnerId").ValueKind);
        Assert.DoesNotContain(incident.ToString(), seenByB.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await clientB.DeleteAsync($"/api/v1/vehicles/{id}/plates/{wrongPlate}"), HttpStatusCode.NotFound)));

        // Never A's report or A's status entry.
        var reportsB = await JsonAsync(await clientB.GetAsync($"/api/v1/vehicles/{id}/reports"));
        Assert.Empty(reportsB.GetProperty("involvements").EnumerateArray());
        var statusB = await JsonAsync(await clientB.GetAsync($"/api/v1/vehicles/{id}/status"));
        Assert.Empty(statusB.GetProperty("entries").EnumerateArray());
        Assert.DoesNotContain("Acme", statusB.GetRawText());

        // Nor A's incident, its vehicles, or an entry on it.
        var entry = (await JsonAsync(await clientA.GetAsync($"/api/v1/incidents/{incident}/vehicles")))
            .GetProperty("vehicles")[0].GetProperty("involvementId").GetGuid();
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await clientB.GetAsync($"/api/v1/incidents/{incident}/vehicles"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await clientB.PostAsync($"/api/v1/incidents/{incident}/vehicles/{entry}/refresh"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await clientB.DeleteAsync($"/api/v1/incidents/{incident}/vehicles/{entry}"), HttpStatusCode.NotFound)));

        // Another jurisdiction sees nothing of it.
        foreach (var url in new[] { $"/api/v1/vehicles/{id}", $"/api/v1/vehicles/{id}/reports", $"/api/v1/vehicles/{id}/status", $"/api/v1/vehicles/{id}/lock" })
        {
            var problem = await Problem.ReadAsync(await outside.GetAsync(url), HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
        }
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outside.PostAsync($"/api/v1/vehicles/{id}/lock"), HttpStatusCode.NotFound)));

        // A vehicle with no identifier is its agency's only.
        var unidentified = await JsonAsync(await clientA.PostAsync("/api/v1/vehicles", new
        {
            details = new { vinState = VehicleVinStates.Unknown, makeCode = "FORD", model = Unique("Pickup"), primaryColorCode = "RED" },
        }), HttpStatusCode.Created);
        var hidden = unidentified.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/vehicles/{hidden}")).StatusCode);
        var notFound = await Problem.ReadAsync(await clientB.GetAsync($"/api/v1/vehicles/{hidden}"), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(notFound));
        Assert.DoesNotContain("Pickup", notFound.GetRawText());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await clientB.PostAsync($"/api/v1/vehicles/{hidden}/plates", new { number = NewPlate(), stateCode = "TX" }), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task ALockHeldByAnother_Is409NamingTheHolder_AndTheTakeoverStaysInTheAgency()
    {
        var agency = Guid.NewGuid();
        var holder = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var holding = await host.SignedInAsync(holder);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var otherSupervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var vin = NewVin();
        var id = await CreateVehicleAsync(holding, vin);
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/vehicles/{id}/lock")).StatusCode);

        var refused = await Problem.ReadAsync(await colleague.SaveAsync($"/api/v1/vehicles/{id}", new { details = Details(vin) }), HttpStatusCode.Conflict);
        Assert.StartsWith("record.lock", Problem.Code(refused));
        Assert.Equal(holder.UserId, refused.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(refused.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict,
            (await colleague.PostAsync($"/api/v1/vehicles/{id}/plates", new { number = NewPlate(), stateCode = "TX" })).StatusCode);

        // A supervisor of another agency may not take it, and is not offered it.
        var otherView = await JsonAsync(await otherSupervisor.GetAsync($"/api/v1/vehicles/{id}/lock"));
        Assert.False(otherView.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await otherSupervisor.PostAsync($"/api/v1/vehicles/{id}/lock/take-over", new { reason = "Needed now" }), HttpStatusCode.Forbidden)));

        // The holder's own supervisor may, naming the holder shown.
        var view = await JsonAsync(await supervisor.GetAsync($"/api/v1/vehicles/{id}/lock"));
        Assert.True(view.GetProperty("canTakeOver").GetBoolean());
        var wrongHolder = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/vehicles/{id}/lock/take-over",
            new { reason = "Needed now", expectedHolderUserId = Guid.NewGuid() }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.takeover.conflict", Problem.Code(wrongHolder));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/vehicles/{id}/lock/take-over",
            new { reason = "Needed now", expectedHolderUserId = holder.UserId })).StatusCode);

        // The former holder is told who took it.
        var lost = await Problem.ReadAsync(await holding.PostAsync($"/api/v1/vehicles/{id}/lock/renew"), HttpStatusCode.Conflict);
        Assert.Equal("Needed now", lost.GetProperty("takenOver").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task AnotherAgencysRemovedPlate_IsAnsweredAsAPlateTheVehicleNeverHad()
    {
        var agencyA = Guid.NewGuid();
        var agencyB = Guid.NewGuid();
        using var clientA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyA));
        using var clientB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyB));
        var id = await CreateVehicleAsync(clientA, NewVin(), NewPlate());
        var path = $"/api/v1/vehicles/{id}";
        // A plate entered in error by A: A still sees it, as removed; B never does.
        var wrongNumber = NewPlate();
        var wrongPlate = (await JsonAsync(await clientA.PostAsync($"{path}/plates", new { number = wrongNumber, stateCode = "TX" }),
            HttpStatusCode.Created)).GetProperty("plateId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await clientA.DeleteAsync($"{path}/plates/{wrongPlate}")).StatusCode);

        // As the plate seen on B's report, A's removed plate gets the very refusal a plate the vehicle never had gets.
        var incidentB = await CreateIncidentAsync(clientB);
        var roleB = await host.AddPicklistItemAsync(agencyB, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        async Task<string> RefusedPlateSeenAsync(Guid plateId) => Problem.WithoutTrace((await Problem.ReadAsync(
            await clientB.PostAsync($"/api/v1/incidents/{incidentB}/vehicles", new { vehicleId = id, roleId = roleB, facts = new { plateId } }),
            HttpStatusCode.UnprocessableEntity)).GetRawText());
        var removedRefusal = await RefusedPlateSeenAsync(wrongPlate);
        Assert.Equal(await RefusedPlateSeenAsync(Guid.NewGuid()), removedRefusal);
        Assert.Contains("report.vehicle.plate", removedRefusal);
        Assert.DoesNotContain(wrongPlate.ToString(), removedRefusal, StringComparison.OrdinalIgnoreCase);

        // A reason repeating it: refused to A, who sees the plate, and taken from B as any number the vehicle never had.
        var reason = $"Plate {wrongNumber} was on the tow sheet";
        var towed = new Dictionary<Guid, Guid>
        {
            [agencyA] = await host.AddPicklistItemAsync(agencyA, PicklistTypes.VehicleStatus, VehicleStatusValues.Towed, "Towed"),
            [agencyB] = await host.AddPicklistItemAsync(agencyB, PicklistTypes.VehicleStatus, VehicleStatusValues.Towed, "Towed"),
        };
        async Task<Guid> StatusAsync(ApiClient client, Guid agency) => (await JsonAsync(await client.PostAsync($"{path}/status",
            new { statusId = towed[agency], effectiveDate = "2026-11-20" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var entryA = await StatusAsync(clientA, agencyA);
        Assert.Equal("vehicle.reason.number", Problem.Code(await Problem.ReadAsync(
            await clientA.SendAsync(HttpMethod.Delete, $"{path}/status/{entryA}", new { reason }), HttpStatusCode.UnprocessableEntity)));
        var entryB = await StatusAsync(clientB, agencyB);
        Assert.Equal(HttpStatusCode.NoContent, (await clientB.SendAsync(HttpMethod.Delete, $"{path}/status/{entryB}", new { reason })).StatusCode);
        // A plate B can see is still refused.
        var plateB = await JsonAsync(await clientB.GetAsync(path));
        var visible = Assert.Single(plateB.GetProperty("plates").EnumerateArray()).GetProperty("number").GetString();
        var secondB = await StatusAsync(clientB, agencyB);
        Assert.Equal("vehicle.reason.number", Problem.Code(await Problem.ReadAsync(await clientB.SendAsync(HttpMethod.Delete,
            $"{path}/status/{secondB}", new { reason = $"Plate {visible} was on the tow sheet" }), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task AReportTypeTheReaderCannotRead_IsWithheld_NotShownAsNone()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateVehicleAsync(officer, NewVin());
        var incident = await CreateIncidentAsync(officer);
        var role = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/vehicles", new { vehicleId = id, roleId = role }), HttpStatusCode.Created);

        var all = await JsonAsync(await officer.GetAsync($"/api/v1/vehicles/{id}/reports"));
        Assert.Single(all.GetProperty("involvements").EnumerateArray());
        Assert.Empty(all.GetProperty("withheldReportTypes").EnumerateArray());
        Assert.Equal(incident, all.GetProperty("lastReport").GetProperty("reportId").GetGuid());

        // Reports and property readable, arrests not: the reader's agency's incident is listed, and arrests are named as
        // withheld.
        var noArrests = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noArrests, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.ArrestRead).ToArray());
        using var incidentsOnly = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noArrests));
        var ownIncident = await CreateIncidentAsync(incidentsOnly);
        var ownRole = await host.AddPicklistItemAsync(noArrests, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        await JsonAsync(await incidentsOnly.PostAsync($"/api/v1/incidents/{ownIncident}/vehicles", new { vehicleId = id, roleId = ownRole }),
            HttpStatusCode.Created);
        var partial = await JsonAsync(await incidentsOnly.GetAsync($"/api/v1/vehicles/{id}/reports"));
        Assert.Equal(ownIncident, Assert.Single(partial.GetProperty("involvements").EnumerateArray()).GetProperty("ownerId").GetGuid());
        Assert.Equal(JsonValueKind.Array, partial.GetProperty("propertyInvolvements").ValueKind);
        Assert.Equal(["Arrest"], partial.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));

        // Neither incidents nor arrests: the vehicle's entries are withheld (null), never an empty list.
        var noReports = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noReports, RoleNames.Officer, RolePermissions.For(RoleNames.Officer)
            .Where(p => p is not Permissions.IncidentRead and not Permissions.ArrestRead and not Permissions.CitationRead).ToArray());
        using var neither = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noReports));
        var none = await JsonAsync(await neither.GetAsync($"/api/v1/vehicles/{id}/reports"));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("involvements").ValueKind);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("propertyInvolvements").ValueKind);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("lastReport").ValueKind);
        Assert.Equal(["Incident", "Arrest", "Citation"], none.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));

        // Without property.read too, but with citation.read: the citations come through their links, so they are not withheld.
        var noProperty = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noProperty, RoleNames.Officer, RolePermissions.For(RoleNames.Officer)
            .Where(p => p is not Permissions.IncidentRead and not Permissions.ArrestRead and not Permissions.PropertyRead).ToArray());
        using var vehiclesOnly = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noProperty));
        var bare = await JsonAsync(await vehiclesOnly.GetAsync($"/api/v1/vehicles/{id}/reports"));
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("involvements").ValueKind);
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("propertyInvolvements").ValueKind);
        Assert.Equal(["Incident", "Arrest"], bare.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));
    }

    [Fact]
    public async Task WithoutNameOrPropertyRead_PeopleAndPropertyAreWithheld_NotShownAsNone()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateVehicleAsync(officer, NewVin());
        var owner = await CreatePersonAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/vehicles/{id}/persons",
            new { nameId = owner, role = VehiclePersonRoles.RegisteredOwner, basis = VehiclePersonBases.Registration }), HttpStatusCode.Created);
        var incident = await CreateIncidentAsync(officer);

        var noNames = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noNames, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.NameRead and not Permissions.PropertyRead).ToArray());
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noNames));
        var otherIncident = await CreateIncidentAsync(reader);

        var read = await JsonAsync(await reader.GetAsync($"/api/v1/vehicles/{id}"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("personLinks").ValueKind);
        Assert.DoesNotContain(owner.ToString(), read.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await reader.GetAsync($"/api/v1/vehicles/{id}/reports")))
            .GetProperty("propertyInvolvements").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await reader.GetAsync($"/api/v1/incidents/{otherIncident}/vehicles")))
            .GetProperty("propertyVehicles").ValueKind);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await reader.GetAsync($"/api/v1/vehicles?personNameId={owner}"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await reader.PostAsync($"/api/v1/vehicles/{id}/persons",
            new { nameId = owner, role = VehiclePersonRoles.Lessee, basis = VehiclePersonBases.Registration }), HttpStatusCode.Forbidden)));

        // With both, the same reads show them.
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/vehicles/{id}"))).GetProperty("personLinks").EnumerateArray());
        Assert.Equal(JsonValueKind.Array, (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incident}/vehicles")))
            .GetProperty("propertyVehicles").ValueKind);
        Assert.Equal(id, Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/vehicles?personNameId={owner}")))
            .GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ATakeoverWithoutRecordsRead_Is403_WhetherOrNotTheVehicleIsThere()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.RecordsRead).ToArray());
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateVehicleAsync(holder, NewVin());
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/vehicles/{id}/lock")).StatusCode);

        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        foreach (var target in new[] { id, Guid.NewGuid() })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
                await supervisor.PostAsync($"/api/v1/vehicles/{target}/lock/take-over", new { reason = "Needed now" }), HttpStatusCode.Forbidden)));
        }
    }

    [Fact]
    public async Task ASaveOrRestoreOntoAnIndexedVin_Is409_AndWithheldFromAWriterWhoMayNotRead()
    {
        var agency = Guid.NewGuid();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var vin = NewVin();
        var existing = await CreateVehicleAsync(supervisor, vin);
        var other = await CreateVehicleAsync(supervisor, NewVin());

        // A save that gives another vehicle this VIN meets the VIN rule as a create does.
        var saved = await Problem.ReadAsync(await supervisor.SaveAsync($"/api/v1/vehicles/{other}", new { details = Details(vin) }), HttpStatusCode.Conflict);
        Assert.Equal("vehicle.possible-duplicate", Problem.Code(saved));
        Assert.True(saved.GetProperty("blocked").GetBoolean());
        Assert.Equal(existing, Assert.Single(saved.GetProperty("matches").EnumerateArray()).GetProperty("vehicleId").GetGuid());

        // So does a restore, once the VIN was given to another vehicle while this one was deleted.
        var restoreVin = NewVin();
        var deleted = await CreateVehicleAsync(supervisor, restoreVin);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/vehicles/{deleted}")).StatusCode);
        var replacement = await CreateVehicleAsync(supervisor, restoreVin);
        var restored = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/vehicles/{deleted}/restore"), HttpStatusCode.Conflict);
        Assert.Equal("vehicle.possible-duplicate", Problem.Code(restored));
        Assert.Equal(replacement, Assert.Single(restored.GetProperty("matches").EnumerateArray()).GetProperty("vehicleId").GetGuid());
        Assert.DoesNotContain(restoreVin, restored.GetRawText());

        // A role without the index's read holds neither its write nor its delete (D34, roadmap 1.3 PR 6), so it saves and
        // restores nothing and is told of no match.
        var noRead = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noRead, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.VehicleRead).ToArray());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, noRead));
        var withheldSave = await writer.SaveAsync($"/api/v1/vehicles/{other}", new { details = Details(vin) });
        Assert.Equal(HttpStatusCode.Forbidden, withheldSave.StatusCode);
        Assert.DoesNotContain(existing.ToString(), await withheldSave.Content.ReadAsStringAsync());
        var withheldRestore = await writer.PostAsync($"/api/v1/vehicles/{deleted}/restore");
        Assert.Equal(HttpStatusCode.Forbidden, withheldRestore.StatusCode);
        Assert.DoesNotContain(replacement.ToString(), await withheldRestore.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PlatesPeopleAndStatuses_AreRecordedEndedAndRemoved()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateVehicleAsync(officer, NewVin());
        var path = $"/api/v1/vehicles/{id}";

        // A plate: recorded, ended, a second one removed as entered in error.
        var plate = await JsonAsync(await officer.PostAsync($"{path}/plates", new { number = NewPlate(), stateCode = "TX", fromDate = "2025-03-01" }),
            HttpStatusCode.Created);
        var plateId = plate.GetProperty("plateId").GetGuid();
        Assert.Equal(JsonValueKind.Array, plate.GetProperty("crossReferences").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{path}/plates/{plateId}/end", new { toDate = "2026-02-01" })).StatusCode);
        var second = (await JsonAsync(await officer.PostAsync($"{path}/plates", new { number = NewPlate(), stateUnknown = true }), HttpStatusCode.Created))
            .GetProperty("plateId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/plates/{second}")).StatusCode);
        var plates = (await JsonAsync(await officer.GetAsync(path))).GetProperty("plates").EnumerateArray().ToList();
        Assert.False(plates.Single(p => p.GetProperty("id").GetGuid() == plateId).GetProperty("isCurrent").GetBoolean());
        Assert.True(plates.Single(p => p.GetProperty("id").GetGuid() == second).GetProperty("isRemoved").GetBoolean());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.DeleteAsync($"{path}/plates/{Guid.NewGuid()}"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{path}/plates/{Guid.NewGuid()}/end", new { toDate = "2026-02-01" }), HttpStatusCode.NotFound)));

        // A person: linked, ended, removed. A name that is not there is about the body: 422.
        var nameId = await CreatePersonAsync(officer);
        var link = await JsonAsync(await officer.PostAsync($"{path}/persons", new
        {
            nameId, role = VehiclePersonRoles.RegisteredOwner, basis = VehiclePersonBases.Registration, fromDate = "2024-06-01",
        }), HttpStatusCode.Created);
        var linkId = link.GetProperty("id").GetGuid();
        var linked = Assert.Single((await JsonAsync(await officer.GetAsync(path))).GetProperty("personLinks").EnumerateArray());
        Assert.Equal(nameId, linked.GetProperty("nameId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{path}/persons/{linkId}/end", new { toDate = "2026-01-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/persons/{linkId}")).StatusCode);
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(await officer.PostAsync($"{path}/persons", new
        {
            nameId = Guid.NewGuid(), role = VehiclePersonRoles.RegisteredOwner, basis = VehiclePersonBases.Registration,
        }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.DeleteAsync($"{path}/persons/{Guid.NewGuid()}"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{path}/persons/{Guid.NewGuid()}/end", new { toDate = "2026-01-01" }), HttpStatusCode.NotFound)));

        // A status: recorded by the officer, removed by the supervisor with a reason.
        var towed = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleStatus, VehicleStatusValues.Towed, "Towed");
        var entry = (await JsonAsync(await officer.PostAsync($"{path}/status", new { statusId = towed, effectiveDate = "2026-11-20" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var history = await JsonAsync(await officer.GetAsync($"{path}/status"));
        Assert.Equal(entry, Assert.Single(history.GetProperty("entries").EnumerateArray()).GetProperty("id").GetGuid());
        var noReason = await Problem.ReadAsync(await supervisor.SendAsync(HttpMethod.Delete, $"{path}/status/{entry}", new { }), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("Reason", out _));
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.SendAsync(HttpMethod.Delete, $"{path}/status/{entry}", new { reason = "Wrong vehicle" })).StatusCode);
        Assert.True(Assert.Single((await JsonAsync(await officer.GetAsync($"{path}/status"))).GetProperty("entries").EnumerateArray())
            .GetProperty("isRemoved").GetBoolean());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await supervisor.SendAsync(HttpMethod.Delete, $"{path}/status/{Guid.NewGuid()}", new { reason = "Wrong vehicle" }), HttpStatusCode.NotFound)));

        // A status on a report that is not there is about the body: 422.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await officer.PostAsync($"{path}/status", new
        {
            statusId = towed, effectiveDate = "2026-11-21", sourceOwnerType = "Incident", sourceOwnerId = Guid.NewGuid(),
        })).StatusCode);
    }

    [Fact]
    public async Task Supervisor_DeletesAndRestores_AndTheDeletedVehicleIsGoneUntilRestored()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateVehicleAsync(client, NewVin());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/vehicles/{id}")).StatusCode);
        var gone = await Problem.ReadAsync(await client.GetAsync($"/api/v1/vehicles/{id}"), HttpStatusCode.NotFound);
        Assert.Contains("jurisdiction", gone.GetProperty("detail").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/vehicles/{id}/restore")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/vehicles/{id}")).StatusCode);
    }

    [Fact]
    public async Task TheVehiclesOnAnIncident_AreLinkedSavedMovedRefreshedAndUnlinked()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var plate = NewPlate();
        var vehicle = await CreateVehicleAsync(client, NewVin(), plate);
        var incident = await CreateIncidentAsync(client);
        var involved = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        var suspect = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Suspect", "Suspect vehicle");
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, VehicleInvolvementRoles.Stolen, "Stolen");
        var path = $"/api/v1/incidents/{incident}/vehicles";

        var link = await JsonAsync(await client.PostAsync(path, new
        {
            vehicleId = vehicle, roleId = involved, involvedOn = "2026-11-20", facts = new { damage = "Front bumper", isCommercial = false },
        }), HttpStatusCode.Created);
        var entry = link.GetProperty("involvementId").GetGuid();
        Assert.False(link.GetProperty("linkedToExisting").GetBoolean());

        // The same vehicle in the same role again: the existing entry.
        var again = await JsonAsync(await client.PostAsync(path, new { vehicleId = vehicle, roleId = involved }));
        Assert.Equal(entry, again.GetProperty("involvementId").GetGuid());
        Assert.True(again.GetProperty("linkedToExisting").GetBoolean());

        var list = await JsonAsync(await client.GetAsync(path));
        var row = Assert.Single(list.GetProperty("vehicles").EnumerateArray());
        Assert.Equal(vehicle, row.GetProperty("vehicleId").GetGuid());
        Assert.Equal(plate, row.GetProperty("plateNumber").GetString());
        Assert.Equal("Front bumper", row.GetProperty("damage").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{path}/{entry}", new { facts = new { damage = "Rear quarter", remarks = "Hit and run" } })).StatusCode);
        Assert.Equal("Rear quarter", (await JsonAsync(await client.GetAsync(path))).GetProperty("vehicles")[0].GetProperty("damage").GetString());
        var noFacts = await Problem.ReadAsync(await client.PutAsync($"{path}/{entry}", new { }), HttpStatusCode.BadRequest);
        Assert.True(noFacts.GetProperty("errors").TryGetProperty("Facts", out _));

        var moved = (await JsonAsync(await client.PutAsync($"{path}/{entry}/role", new { roleId = suspect, involvedOn = "2026-11-20" })))
            .GetProperty("involvementId").GetGuid();
        Assert.NotEqual(entry, moved);
        Assert.Equal("Suspect", (await JsonAsync(await client.GetAsync(path))).GetProperty("vehicles")[0].GetProperty("roleValue").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{path}/{moved}/refresh")).StatusCode);

        // An entry not on this incident, a vehicle that is not there, and a property-loss role.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.PostAsync($"{path}/{entry}/refresh"), HttpStatusCode.NotFound)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync(path, new { vehicleId = Guid.NewGuid(), roleId = involved })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync(path, new { vehicleId = vehicle, roleId = stolen })).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await client.GetAsync($"/api/v1/incidents/{Guid.NewGuid()}/vehicles"), HttpStatusCode.NotFound)));

        // The vehicle's reports list the incident.
        Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/vehicles/{vehicle}/reports"))).GetProperty("involvements").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{path}/{moved}")).StatusCode);
        Assert.Empty((await JsonAsync(await client.GetAsync(path))).GetProperty("vehicles").EnumerateArray());
    }

    [Fact]
    public async Task ABodyWithoutTheVinState_IsRefused_SoASaveNeverClearsTheVinSilently()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var vin = NewVin();
        var id = await CreateVehicleAsync(client, vin);

        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await client.SaveAsync($"/api/v1/vehicles/{id}", new { details = new { makeCode = "FORD" } }), HttpStatusCode.BadRequest)));
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/vehicles", new { details = new { makeCode = "FORD", model = "F-150" } }), HttpStatusCode.BadRequest)));

        var read = await JsonAsync(await client.GetAsync($"/api/v1/vehicles/{id}"));
        Assert.Equal(vin, read.GetProperty("vin").GetString());
        Assert.Equal("HOND", read.GetProperty("makeCode").GetString());
    }

    [Fact]
    public async Task ARepeatLink_IsStillTheCommand_SoARoleThatMayNotWriteRecordsIsRefused()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.RecordsWrite).ToArray());
        var involved = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var vehicle = await CreateVehicleAsync(officer, NewVin());
        var other = await CreateVehicleAsync(officer, NewVin(), NewPlate());
        var otherPlate = (await JsonAsync(await officer.GetAsync($"/api/v1/vehicles/{other}"))).GetProperty("plates")[0].GetProperty("id").GetGuid();
        var path = $"/api/v1/incidents/{incident}/vehicles";

        // A plate of another vehicle is not this vehicle's plate seen; a role that is not there is refused.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await officer.PostAsync(path, new { vehicleId = vehicle, roleId = involved, facts = new { plateId = otherPlate } })).StatusCode);
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync(path, new { vehicleId = vehicle, roleId = Guid.NewGuid() }), HttpStatusCode.UnprocessableEntity)));

        await JsonAsync(await officer.PostAsync(path, new { vehicleId = vehicle, roleId = involved }), HttpStatusCode.Created);
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        Assert.Single((await JsonAsync(await reader.GetAsync(path))).GetProperty("vehicles").EnumerateArray());
        var repeat = await reader.PostAsync(path, new { vehicleId = vehicle, roleId = involved });
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(repeat, HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task NumbersNeverTravelInAUrl_AndEveryRouteIsInTheDocument()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var search in new[] { "/api/v1/vehicles/matches", "/api/v1/vehicles/search/plate", "/api/v1/vehicles/search/vin" })
            Assert.False(paths.GetProperty(search).TryGetProperty("get", out _), $"{search} must not be a GET.");
        var listParameters = paths.GetProperty("/api/v1/vehicles").GetProperty("get").GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()!).ToList();
        Assert.Contains("MakeCode", listParameters);
        Assert.DoesNotContain(listParameters, p => p.Contains("vin", StringComparison.OrdinalIgnoreCase)
            || p.Contains("plate", StringComparison.OrdinalIgnoreCase) || p.Contains("ownerApplied", StringComparison.OrdinalIgnoreCase));

        foreach (var path in new[]
        {
            "/api/v1/vehicles", "/api/v1/vehicles/{id}", "/api/v1/vehicles/by-number/{recordNumber}", "/api/v1/vehicles/{id}/cross-references",
            "/api/v1/vehicles/{id}/reports", "/api/v1/vehicles/{id}/status", "/api/v1/vehicles/{id}/status/{entryId}",
            "/api/v1/vehicles/{id}/restore", "/api/v1/vehicles/{id}/plates", "/api/v1/vehicles/{id}/plates/{plateId}",
            "/api/v1/vehicles/{id}/plates/{plateId}/end", "/api/v1/vehicles/{id}/persons", "/api/v1/vehicles/{id}/persons/{linkId}",
            "/api/v1/vehicles/{id}/persons/{linkId}/end", "/api/v1/vehicles/{id}/lock", "/api/v1/vehicles/{id}/lock/renew",
            "/api/v1/vehicles/{id}/lock/take-over", "/api/v1/incidents/{id}/vehicles", "/api/v1/incidents/{id}/vehicles/{involvementId}",
            "/api/v1/incidents/{id}/vehicles/{involvementId}/role", "/api/v1/incidents/{id}/vehicles/{involvementId}/refresh",
        })
        {
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }
    }

    private sealed record VehicleDetails(
        string VinState, string? Vin, int? ModelYear, string? MakeCode, string? Model, string? StyleCode, string? PrimaryColorCode);

    private static VehicleDetails Details(string vin, string? model = null) =>
        new(VehicleVinStates.Known, vin, 2003, "HOND", model ?? Unique("Accord"), "4D", "SIL");

    internal static async Task<Guid> CreateVehicleAsync(ApiClient client, string vin, string? plate = null)
    {
        object body = plate is null
            ? new { details = Details(vin) }
            : new { details = Details(vin), plate = new { number = plate, stateCode = "TX" } };
        return (await JsonAsync(await client.PostAsync("/api/v1/vehicles", body), HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task ACitationsVehicleLink_ReadLinkedRelinkedAndHandedBack_LeavesTheCitationAsItWas()
    {
        var agency = Guid.NewGuid();
        var records = await host.CreateUserAsync(RoleNames.Records, agency);
        using var client = await host.SignedInAsync(records);
        var plate = NewPlate();
        var citation = await host.AddIssuedCitationWithVehicleAsync(agency, plate);
        var vehicle = await CreateVehicleAsync(client, NewVin());
        var other = await CreateVehicleAsync(client, NewVin());
        var path = $"/api/v1/citations/{citation}/vehicle-link";
        var citationJson = (await JsonAsync(await client.GetAsync($"/api/v1/citations/{citation}"))).GetRawText();

        // Not reached by the indexer yet.
        Assert.Equal("None", (await JsonAsync(await client.GetAsync(path))).GetProperty("state").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(path, new { vehicleId = vehicle })).StatusCode);
        var linked = await JsonAsync(await client.GetAsync(path));
        Assert.Equal(("Linked", "User", vehicle), (linked.GetProperty("state").GetString(), linked.GetProperty("linkedBy").GetString(),
            linked.GetProperty("vehicleId").GetGuid()));
        Assert.True(linked.GetProperty("vehicleRecordNumber").GetInt64() > 0);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(path, new { vehicleId = other })).StatusCode);
        Assert.Equal(other, (await JsonAsync(await client.GetAsync(path))).GetProperty("vehicleId").GetGuid());
        var reports = await JsonAsync(await client.GetAsync($"/api/v1/vehicles/{other}/reports"));
        Assert.Equal(citation, Assert.Single(reports.GetProperty("citationLinks").EnumerateArray()).GetProperty("citationId").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path)).StatusCode);
        var pending = await JsonAsync(await client.GetAsync(path));
        Assert.Equal("Pending", pending.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("vehicleId").ValueKind);
        Assert.Empty((await JsonAsync(await client.GetAsync("/api/v1/citations/vehicle-links"))).GetProperty("items").EnumerateArray());

        // A vehicle that is not there, the body's id: 422. A state the list does not hold: 400.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PutAsync(path, new { vehicleId = Guid.NewGuid() })).StatusCode);
        await Problem.ReadAsync(await client.GetAsync("/api/v1/citations/vehicle-links?state=Linked"), HttpStatusCode.BadRequest);

        // The citation, as its own route returns it (and its print is built from it), never moved; no plate in a URL or audit row.
        Assert.Equal(citationJson, (await JsonAsync(await client.GetAsync($"/api/v1/citations/{citation}"))).GetRawText());
        Assert.Equal(0, await host.AuditRowsContainingAsync(plate));
    }

    [Fact]
    public async Task ACitationsVehicleLink_IsRefused_Unauthenticated_WithoutTheToken_UnderAnothersLock_AndOutsideTheAgency()
    {
        var agency = Guid.NewGuid();
        var records = await host.CreateUserAsync(RoleNames.Records, agency);
        using var client = await host.SignedInAsync(records);
        var citation = await host.AddIssuedCitationWithVehicleAsync(agency, NewPlate());
        var vehicle = await CreateVehicleAsync(client, NewVin());
        var path = $"/api/v1/citations/{citation}/vehicle-link";

        using (var anonymous = host.NewClient())
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(await anonymous.GetAsync(path), HttpStatusCode.Unauthorized)));
        var noToken = await client.SendAsync(HttpMethod.Put, path, new { vehicleId = vehicle }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(noToken, HttpStatusCode.BadRequest)));

        // Another agency's citation is not found, by its link or its list.
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        await Problem.ReadAsync(await stranger.GetAsync(path), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await stranger.PutAsync(path, new { vehicleId = vehicle }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await stranger.DeleteAsync(path), HttpStatusCode.NotFound);

        // Without vehicle.read, the link is withheld: 403. Without citation.write, no link is made: 403.
        var noVehicles = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noVehicles, RoleNames.Records,
            RolePermissions.For(RoleNames.Records).Where(p => p is not Permissions.VehicleRead).ToArray());
        using var blind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, noVehicles));
        var blindCitation = await host.AddIssuedCitationWithVehicleAsync(noVehicles, NewPlate());
        await Problem.ReadAsync(await blind.GetAsync($"/api/v1/citations/{blindCitation}/vehicle-link"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await blind.GetAsync("/api/v1/citations/vehicle-links"), HttpStatusCode.Forbidden);
        var readOnly = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(readOnly, RoleNames.Records,
            RolePermissions.For(RoleNames.Records).Where(p => p is not Permissions.CitationWrite).ToArray());
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, readOnly));
        var readerCitation = await host.AddIssuedCitationWithVehicleAsync(readOnly, NewPlate());
        await Problem.ReadAsync(await reader.PutAsync($"/api/v1/citations/{readerCitation}/vehicle-link", new { vehicleId = vehicle }),
            HttpStatusCode.Forbidden);
        Assert.Equal("None", (await JsonAsync(await reader.GetAsync($"/api/v1/citations/{readerCitation}/vehicle-link"))).GetProperty("state").GetString());

        // Another user's live lock on the citation: 409.
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        Assert.Equal(HttpStatusCode.NoContent, (await colleague.PostAsync($"/api/v1/citations/{citation}/lock")).StatusCode);
        Assert.Equal("record.locked", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync(path, new { vehicleId = vehicle }), HttpStatusCode.Conflict)));
        Assert.Equal("record.locked", Problem.Code(await Problem.ReadAsync(
            await client.DeleteAsync(path), HttpStatusCode.Conflict)));
    }

    private static string Unique(string text) => $"{text} {Guid.NewGuid():N}"[..(text.Length + 9)];

    /// <summary>A plate number unique per call: letters and digits, never a VIN's characters in a row.</summary>
    private static string NewPlate() => ("P" + Guid.NewGuid().ToString("N")[..6]).ToUpperInvariant();

    /// <summary>A random 17-character VIN with a correct check digit, so it raises no warning.</summary>
    internal static string NewVin()
    {
        const string allowed = "ABCDEFGHJKLMNPRSTUVWXYZ0123456789";
        var chars = new char[17];
        for (var i = 0; i < 17; i++)
            chars[i] = allowed[Random.Shared.Next(allowed.Length)];
        int[] weights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];
        var sum = 0;
        for (var i = 0; i < 17; i++)
            sum += Value(chars[i]) * weights[i];
        var check = sum % 11;
        chars[8] = check == 10 ? 'X' : (char)('0' + check);
        return new string(chars);

        static int Value(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            'A' or 'J' => 1, 'B' or 'K' or 'S' => 2, 'C' or 'L' or 'T' => 3, 'D' or 'M' or 'U' => 4,
            'E' or 'N' or 'V' => 5, 'F' or 'W' => 6, 'G' or 'P' or 'X' => 7, 'H' or 'Y' => 8, 'R' or 'Z' => 9,
            _ => 0,
        };
    }
}

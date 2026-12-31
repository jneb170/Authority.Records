using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The property index through the HTTP API (roadmap 1.10 PR 4), end to end over the real host: the item workflow, the
/// duplicate check, the refusals, who can see what across agencies and jurisdictions, numbers kept out of URLs, and the
/// property on an incident.
/// </summary>
public sealed class PropertyApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_CreatesLocksSavesReadsBackReleasesListsAndCrossReferences()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var make = Unique("Lenovo");
        var serial = Serial();

        var created = await client.PostAsync("/api/v1/property", Item(make, serial, model: "T14"));
        var result = await JsonAsync(created, HttpStatusCode.Created);
        var id = result.GetProperty("id").GetGuid();
        Assert.True(result.GetProperty("recordNumber").GetInt64() > 0);
        Assert.Empty(result.GetProperty("crossReferences").EnumerateArray());
        Assert.Equal($"/api/v1/property/{id}", created.Headers.Location?.OriginalString);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/property/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/property/{id}/lock/renew")).StatusCode);

        var saved = await JsonAsync(await client.SaveAsync($"/api/v1/property/{id}", Item(make, serial, model: "T14 Gen 3", color: "Black")));
        Assert.Contains(saved.GetProperty("changedFields").EnumerateArray(), f => f.GetString() == "Model");
        Assert.Empty(saved.GetProperty("crossReferences").EnumerateArray());

        var readResponse = await client.GetAsync($"/api/v1/property/{id}");
        Assert.True(readResponse.Headers.CacheControl?.NoStore, "Record responses must not be cached.");
        var read = await JsonAsync(readResponse);
        Assert.Equal("T14 Gen 3", read.GetProperty("model").GetString());
        Assert.Equal("Black", read.GetProperty("color").GetString());
        Assert.Equal(serial, read.GetProperty("serialNumber").GetString());
        Assert.True(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(officer.UserId, read.GetProperty("lockedByUserId").GetGuid());
        Assert.True(read.GetProperty("enteredByYourAgency").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/property/{id}/lock")).StatusCode);
        Assert.False((await JsonAsync(await client.GetAsync($"/api/v1/property/{id}"))).GetProperty("isLocked").GetBoolean());

        var page = await JsonAsync(await client.GetAsync($"/api/v1/property?make={Uri.EscapeDataString(make.ToLowerInvariant())}&propertyDescriptionCode=07"));
        Assert.Equal(id, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());

        // A second entry of the same item, created past the duplicate check, is each other's cross-reference.
        var second = await JsonAsync(await client.PostAsync("/api/v1/property", Item(make, serial, reviewed: [id])), HttpStatusCode.Created);
        var secondId = second.GetProperty("id").GetGuid();
        Assert.Contains(second.GetProperty("crossReferences").EnumerateArray(), c => c.GetProperty("propertyItemId").GetGuid() == id);
        var crossReferences = await JsonAsync(await client.GetAsync($"/api/v1/property/{id}/cross-references"));
        var candidate = Assert.Single(crossReferences.EnumerateArray());
        Assert.Equal(secondId, candidate.GetProperty("propertyItemId").GetGuid());
        Assert.Contains(candidate.GetProperty("evidence").EnumerateArray(), e => e.GetProperty("code").GetString() == "SERIAL_AND_MAKE");
        Assert.DoesNotContain(serial, crossReferences.GetRawText());

        var none = await JsonAsync(await client.GetAsync($"/api/v1/property/{id}/reports"));
        Assert.Empty(none.GetProperty("involvements").EnumerateArray());
        Assert.Empty(none.GetProperty("withheldReportTypes").EnumerateArray());
    }

    [Fact]
    public async Task TheVersion_MovesWithASave_NotWithTheLock_AndAStaleSaveIs409Concurrency()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var make = Unique("Sony");
        var serial = Serial();
        var id = await CreateItemAsync(client, make, serial, model: "A7");
        var path = $"/api/v1/property/{id}";

        var original = (await JsonAsync(await client.GetAsync(path))).GetProperty("version").GetGuid();
        Assert.NotEqual(Guid.Empty, original);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{path}/lock")).StatusCode);
        Assert.Equal(original, (await JsonAsync(await client.GetAsync(path))).GetProperty("version").GetGuid());

        // The version the edit began with: saved, and the item gets a new version.
        await JsonAsync(await client.PutAsync(path, Save(make, serial, "A7 III", original)));
        var current = (await JsonAsync(await client.GetAsync(path))).GetProperty("version").GetGuid();
        Assert.NotEqual(original, current);

        // That version again is stale: refused, and nothing changes.
        var stale = await Problem.ReadAsync(await client.PutAsync(path, Save(make, serial, "Stale edit", original)), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        var read = await JsonAsync(await client.GetAsync(path));
        Assert.Equal("A7 III", read.GetProperty("model").GetString());
        Assert.Equal(current, read.GetProperty("version").GetGuid());

        // A save that sends no version is refused, naming the field (1.25 cleanup B), and nothing changes.
        var missing = await Problem.ReadAsync(await client.PutAsync(path, new
        {
            details = new { propertyDescriptionCode = "07", isIdentifiable = true, make, model = "Unversioned edit", serialNumberState = "Known", serialNumber = serial },
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));
        Assert.True(missing.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
        Assert.Equal("A7 III", (await JsonAsync(await client.GetAsync(path))).GetProperty("model").GetString());

        // The current version saves.
        await JsonAsync(await client.PutAsync(path, Save(make, serial, "A7 IV", current)));
        Assert.Equal("A7 IV", (await JsonAsync(await client.GetAsync(path))).GetProperty("model").GetString());

        static object Save(string make, string serial, string model, Guid expectedVersion) => new
        {
            details = new { propertyDescriptionCode = "07", isIdentifiable = true, make, model, serialNumberState = "Known", serialNumber = serial },
            expectedVersion,
        };
    }

    [Fact]
    public async Task Supervisor_DeletesAndRestores_AndTheDeletedItemIsGoneUntilRestored()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateItemAsync(client, Unique("Trek"), Serial());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/property/{id}")).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync($"/api/v1/property/{id}"), HttpStatusCode.NotFound)));

        var restored = await JsonAsync(await client.PostAsync($"/api/v1/property/{id}/restore"));
        Assert.Equal(JsonValueKind.Array, restored.ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/property/{id}")).StatusCode);

        // An officer may not delete: it is supervisory, because the item is shared.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.DeleteAsync($"/api/v1/property/{id}"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task Create_MatchingAnExistingItem_Is409WithTheCandidates_UntilTheyAreReviewed()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var make = Unique("Apple");
        var serial = Serial();
        var existing = await CreateItemAsync(client, make, serial);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/property", Item(make, serial)), HttpStatusCode.Conflict);

        Assert.Equal("property.possible-duplicate", Problem.Code(problem));
        Assert.False(problem.GetProperty("reasonRequired").GetBoolean());
        Assert.False(problem.GetProperty("reasonMissing").GetBoolean());
        var match = Assert.Single(problem.GetProperty("matches").EnumerateArray());
        Assert.Equal(existing, match.GetProperty("propertyItemId").GetGuid());
        Assert.NotEmpty(match.GetProperty("evidence").EnumerateArray());
        Assert.DoesNotContain(serial, problem.GetRawText());

        // The agency asks for a reason: reviewing the candidate is not enough on its own.
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.PropertyDuplicateMatch, PropertyDuplicateMatchModes.RequireReason);
        var noReason = await Problem.ReadAsync(await client.PostAsync("/api/v1/property", Item(make, serial, reviewed: [existing])), HttpStatusCode.Conflict);
        Assert.True(noReason.GetProperty("reasonRequired").GetBoolean());
        Assert.True(noReason.GetProperty("reasonMissing").GetBoolean());

        var created = await client.PostAsync("/api/v1/property", Item(make, serial, reviewed: [existing], reason: "Two laptops, one serial on the invoice"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var page = await JsonAsync(await client.GetAsync($"/api/v1/property?make={Uri.EscapeDataString(make)}"));
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task InvalidFields_Return400WithTheValidatorsFieldNames()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var create = await Problem.ReadAsync(await client.PostAsync("/api/v1/property", new
        {
            details = new { propertyDescriptionCode = "", serialNumberState = "Known", caliber = "9mm" },
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(create));
        var errors = create.GetProperty("errors");
        Assert.Equal("Choose a property description.", errors.GetProperty("Details.PropertyDescriptionCode")[0].GetString());
        Assert.True(errors.TryGetProperty("Details.SerialNumber", out _), create.GetRawText());
        Assert.True(errors.TryGetProperty("Details.Caliber", out _), create.GetRawText());
        var empty = await Problem.ReadAsync(await client.PostAsync("/api/v1/property", new { }), HttpStatusCode.BadRequest);
        Assert.True(empty.GetProperty("errors").TryGetProperty("Details", out _), empty.GetRawText());

        // A save is held to the same rules, and a page size over the maximum is the list query's 400.
        var id = await CreateItemAsync(client, Unique("Dell"), Serial());
        var save = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/property/{id}", new
        {
            details = new { propertyDescriptionCode = "99", isIdentifiable = true, make = new string('x', 51) },
        }), HttpStatusCode.BadRequest);
        Assert.True(save.GetProperty("errors").TryGetProperty("Details.PropertyDescriptionCode", out _), save.GetRawText());
        Assert.True(save.GetProperty("errors").TryGetProperty("Details.Make", out _), save.GetRawText());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/property?pageSize=100000")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/property?sort=serial")).StatusCode);

        var matches = await Problem.ReadAsync(await client.PostAsync("/api/v1/property/matches", new { serialNumber = "AB1" }), HttpStatusCode.BadRequest);
        Assert.True(matches.GetProperty("errors").TryGetProperty("SerialNumber", out _), matches.GetRawText());
        var fragment = await Problem.ReadAsync(await client.PostAsync("/api/v1/property/serial-search", new { fragment = "a-1" }), HttpStatusCode.BadRequest);
        Assert.True(fragment.GetProperty("errors").TryGetProperty("Fragment", out _), fragment.GetRawText());
    }

    [Fact]
    public async Task RoleWithoutPropertyReadOrWrite_Is403()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateItemAsync(officer, Unique("Canon"), Serial());

        var noRead = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noRead, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.PropertyRead).ToArray());
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noRead));
        var incident = await CreateIncidentAsync(reader);
        foreach (var refused in new[]
        {
            await reader.GetAsync("/api/v1/property"),
            await reader.GetAsync($"/api/v1/property/{id}"),
            await reader.GetAsync($"/api/v1/property/{id}/cross-references"),
            await reader.GetAsync($"/api/v1/property/{id}/reports"),
            await reader.PostAsync("/api/v1/property/matches", new { serialNumber = "ABCD1234" }),
            await reader.PostAsync("/api/v1/property/serial-search", new { fragment = "ABCD" }),
            await reader.GetAsync($"/api/v1/incidents/{incident}/property"),
            await reader.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = id, roleId = Guid.NewGuid() }),
        })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
        }

        var noWrite = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noWrite, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.PropertyWrite).ToArray());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noWrite));
        foreach (var refused in new[]
        {
            await writer.PostAsync("/api/v1/property", Item(Unique("Nikon"), Serial())),
            await writer.SaveAsync($"/api/v1/property/{id}", Item("Changed", Serial())),
            await writer.PostAsync($"/api/v1/property/{id}/lock"),
            await writer.PostAsync($"/api/v1/property/{id}/lock/take-over", new { reason = "Mine now" }),
        })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
        }

        Assert.Equal(HttpStatusCode.OK, (await writer.GetAsync($"/api/v1/property/{id}")).StatusCode);
    }

    [Fact]
    public async Task IdentifiableItems_AreSharedInTheJurisdiction_ButAnotherAgencysUntellableItemAndAnotherJurisdiction_Are404()
    {
        using var clientA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var clientB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        using var outside = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        var marker = Unique("Marker");

        var shared = await CreateItemAsync(clientA, Unique("Sony"), Serial(), description: marker);
        var cash = (await JsonAsync(await clientA.PostAsync("/api/v1/property", new
        {
            details = new { propertyDescriptionCode = "20", isIdentifiable = false, serialNumberState = "None", description = marker },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var seenByB = await JsonAsync(await clientB.GetAsync($"/api/v1/property/{shared}"));
        Assert.False(seenByB.GetProperty("enteredByYourAgency").GetBoolean());
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("createdBy").ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/property/{cash}")).StatusCode);

        foreach (var (client, id) in new[] { (clientB, cash), (outside, shared), (outside, cash) })
        {
            foreach (var response in new[]
            {
                await client.GetAsync($"/api/v1/property/{id}"),
                await client.GetAsync($"/api/v1/property/{id}/cross-references"),
                await client.GetAsync($"/api/v1/property/{id}/reports"),
                await client.SaveAsync($"/api/v1/property/{id}", new { details = new { propertyDescriptionCode = "20", isIdentifiable = false, serialNumberState = "None" } }),
                await client.PostAsync($"/api/v1/property/{id}/lock"),
            })
            {
                var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
                Assert.Equal("not-found", Problem.Code(problem));
                Assert.DoesNotContain(marker, problem.GetRawText());
            }
        }

        var listedByB = await JsonAsync(await clientB.GetAsync("/api/v1/property?descriptionContains=" + Uri.EscapeDataString(marker) + "&identifiableOnly=false"));
        Assert.Equal(shared, Assert.Single(listedByB.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var listedOutside = await JsonAsync(await outside.GetAsync("/api/v1/property?descriptionContains=" + Uri.EscapeDataString(marker)));
        Assert.Equal(0, listedOutside.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task WhileAnotherUserHoldsTheLock_SaveReleaseAndDelete_Are409NamingTheHolder()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var make = Unique("Bosch");
        var id = await CreateItemAsync(holder, make, Serial());
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/property/{id}/lock")).StatusCode);

        var save = await Problem.ReadAsync(await other.SaveAsync($"/api/v1/property/{id}", Item("Taken", Serial())), HttpStatusCode.Conflict);
        var release = await Problem.ReadAsync(await other.DeleteAsync($"/api/v1/property/{id}/lock"), HttpStatusCode.Conflict);
        var delete = await Problem.ReadAsync(await supervisor.DeleteAsync($"/api/v1/property/{id}"), HttpStatusCode.Conflict);

        Assert.Equal("record.lock.ownership", Problem.Code(save));
        Assert.Equal("record.lock.release.denied", Problem.Code(release));
        Assert.Equal("record.locked", Problem.Code(delete));
        foreach (var problem in new[] { save, release, delete })
        {
            Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
            Assert.Contains("is editing this property item", problem.GetProperty("detail").GetString());
        }
        Assert.False(save.GetProperty("canTakeOver").GetBoolean());
        Assert.True(delete.GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(make, (await JsonAsync(await other.GetAsync($"/api/v1/property/{id}"))).GetProperty("make").GetString());

        // A supervisor takes the lock over with a reason; the holder's next renew says who and why.
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync($"/api/v1/property/{id}/lock/take-over", new { reason = "Officer is off shift" })).StatusCode);
        var renew = await Problem.ReadAsync(await holder.PostAsync($"/api/v1/property/{id}/lock/renew"), HttpStatusCode.Conflict);
        Assert.Equal(supervisorAccount.UserId, renew.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.Equal("Officer is off shift", renew.GetProperty("takenOver").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task NumbersAreSearchedThroughAPostBody_NeverTheQueryString()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var serial = Serial();
        var id = await CreateItemAsync(client, Unique("Garmin"), serial);

        var matches = await JsonAsync(await client.PostAsync("/api/v1/property/matches", new { serialNumber = serial.ToLowerInvariant() }));
        Assert.Equal(id, Assert.Single(matches.EnumerateArray()).GetProperty("propertyItemId").GetGuid());
        Assert.DoesNotContain(serial, matches.GetRawText());

        var found = await JsonAsync(await client.PostAsync("/api/v1/property/serial-search", new { fragment = serial[2..8] }));
        Assert.Equal(id, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // The searches are POSTs (there is no GET to put a number in); the list takes no number.
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        foreach (var url in new[] { $"/api/v1/property/matches?serialNumber={serial}", $"/api/v1/property/serial-search?fragment={serial}" })
        {
            var response = await client.GetAsync(url);
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
            Assert.DoesNotContain(serial, await response.Content.ReadAsStringAsync());
        }
        Assert.False(paths.GetProperty("/api/v1/property/matches").TryGetProperty("get", out _));
        Assert.False(paths.GetProperty("/api/v1/property/serial-search").TryGetProperty("get", out _));
        var listParameters = paths.GetProperty("/api/v1/property").GetProperty("get").GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()!).ToList();
        Assert.Contains("Make", listParameters);
        Assert.DoesNotContain(listParameters, p => p.Contains("serial", StringComparison.OrdinalIgnoreCase)
            || p.Contains("ownerApplied", StringComparison.OrdinalIgnoreCase) || p.Contains("fragment", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PropertyOnAnIncident_LinkReadUpdateMoveRefreshAndUnlink()
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        var recovered = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "5", "Recovered");
        var evidence = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "EVIDENCE", "Evidence");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(client);
        var make = Unique("HP");
        var item = await CreateItemAsync(client, make, Serial(), model: "EliteBook");

        var linked = await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property", new
        {
            propertyItemId = item,
            roleId = stolen,
            facts = new { value = 1200, quantity = 1, remarks = "Taken from the back seat" },
        }), HttpStatusCode.Created);
        var involvement = linked.GetProperty("involvementId").GetGuid();

        Assert.False(linked.GetProperty("linkedToExisting").GetBoolean());

        // The same item in the same role again is a 200 naming the same entry, its facts unchanged.
        var again = await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = stolen, facts = new { value = 5 } }));
        Assert.Equal(involvement, again.GetProperty("involvementId").GetGuid());
        Assert.True(again.GetProperty("linkedToExisting").GetBoolean());

        var entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal(involvement, entry.GetProperty("involvementId").GetGuid());
        Assert.Equal(item, entry.GetProperty("propertyItemId").GetGuid());
        Assert.Equal(1, entry.GetProperty("itemNumber").GetInt32());
        Assert.Equal("7", entry.GetProperty("roleValue").GetString());
        Assert.Equal(1200, entry.GetProperty("value").GetInt64());
        Assert.Equal("EliteBook", entry.GetProperty("model").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}",
            new { facts = new { value = 900, quantity = 2, remarks = "Two of them" } })).StatusCode);
        entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal(900, entry.GetProperty("value").GetInt64());
        Assert.Equal(2, entry.GetProperty("quantity").GetInt32());
        Assert.Equal("Two of them", entry.GetProperty("remarks").GetString());

        // The facts' validator answers with its field names.
        var invalid = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}",
            new { facts = new { value = 5, isValueUnknown = true } }), HttpStatusCode.BadRequest);
        Assert.True(invalid.GetProperty("errors").TryGetProperty("Facts.Value", out _), invalid.GetRawText());

        // Stolen property is not moved to recovered (that would erase the theft); it may move to evidence.
        var toRecovered = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}/role",
            new { roleId = recovered, involvedOn = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd") }), HttpStatusCode.UnprocessableEntity);
        Assert.Contains("erase the theft", toRecovered.GetProperty("detail").GetString());
        var moved = (await JsonAsync(await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}/role", new { roleId = evidence })))
            .GetProperty("involvementId").GetGuid();
        Assert.NotEqual(involvement, moved);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/incidents/{incident}/property/{involvement}/refresh"), HttpStatusCode.NotFound)));
        entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal(moved, entry.GetProperty("involvementId").GetGuid());
        Assert.Equal("EVIDENCE", entry.GetProperty("roleValue").GetString());
        Assert.Equal(900, entry.GetProperty("value").GetInt64());

        // The item is corrected; the report keeps its copy until it is refreshed.
        await JsonAsync(await client.SaveAsync($"/api/v1/property/{item}", Item(make, Serial(), model: "EliteBook 840")));
        entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal("EliteBook", entry.GetProperty("model").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{incident}/property/{moved}/refresh")).StatusCode);
        entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal("EliteBook 840", entry.GetProperty("model").GetString());

        var report = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/property/{item}/reports"))).GetProperty("involvements").EnumerateArray());
        Assert.Equal(incident, report.GetProperty("ownerId").GetGuid());
        Assert.Equal("Incident", report.GetProperty("ownerType").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/incidents/{incident}/property/{moved}")).StatusCode);
        Assert.Empty((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Empty((await JsonAsync(await client.GetAsync($"/api/v1/property/{item}/reports"))).GetProperty("involvements").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/v1/incidents/{incident}/property/{moved}")).StatusCode);
    }

    [Fact]
    public async Task ARecovery_NeedsTheDateRecovered_ReadAsACalendarDate()
    {
        var agency = Guid.NewGuid();
        var recovered = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "5", "Recovered");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(client);
        var item = await CreateItemAsync(client, Unique("Asus"), Serial());

        var undated = await Problem.ReadAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = recovered }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("refused", Problem.Code(undated));

        // A zone after the date does not move it.
        var date = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd");
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = recovered, involvedOn = $"{date}T00:00:00-06:00" }), HttpStatusCode.Created);
        var entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.StartsWith(date, entry.GetProperty("involvedOn").GetString());

        var badDate = await Problem.ReadAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = recovered, involvedOn = "yesterday" }), HttpStatusCode.BadRequest);
        Assert.Equal("bad-request", Problem.Code(badDate));
    }

    [Fact]
    public async Task AnotherAgencysIncident_And_AnEntryOnAnotherIncident_Are404()
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        using var owner = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(owner);
        var otherIncident = await CreateIncidentAsync(owner);
        var marker = Unique("Remark");
        var item = await CreateItemAsync(owner, Unique("Dyson"), Serial());
        var involvement = (await JsonAsync(await owner.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = stolen, facts = new { remarks = marker } }), HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();

        var otherAgencyStolen = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.PropertyInvolvementRole, "7", $"Stolen {Guid.NewGuid():N}");
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var strangersIncident = await CreateIncidentAsync(stranger);
        foreach (var response in new[]
        {
            await stranger.GetAsync($"/api/v1/incidents/{incident}/property"),
            await stranger.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = otherAgencyStolen }),
            await stranger.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}", new { facts = new { remarks = "Mine" } }),
            await stranger.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}/role", new { roleId = otherAgencyStolen }),
            await stranger.PostAsync($"/api/v1/incidents/{incident}/property/{involvement}/refresh"),
            await stranger.DeleteAsync($"/api/v1/incidents/{incident}/property/{involvement}"),
            // Their own incident in the route does not reach another report's entry.
            await stranger.PutAsync($"/api/v1/incidents/{strangersIncident}/property/{involvement}", new { facts = new { remarks = "Mine" } }),
            await stranger.DeleteAsync($"/api/v1/incidents/{strangersIncident}/property/{involvement}"),
            // Nor does the owner's other incident.
            await owner.DeleteAsync($"/api/v1/incidents/{otherIncident}/property/{involvement}"),
        })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(marker, problem.GetRawText());
        }

        Assert.Empty((await JsonAsync(await stranger.GetAsync($"/api/v1/property/{item}/reports"))).GetProperty("involvements").EnumerateArray());
        var kept = Assert.Single((await JsonAsync(await owner.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal(marker, kept.GetProperty("remarks").GetString());
    }

    [Fact]
    public async Task AReportTypeTheReaderCannotRead_IsWithheld_NotShownAsNone()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var item = await CreateItemAsync(officer, Unique("Dell"), Serial());
        await LinkToNewIncidentAsync(officer, agency, item);

        var all = await JsonAsync(await officer.GetAsync($"/api/v1/property/{item}/reports"));
        Assert.Single(all.GetProperty("involvements").EnumerateArray());
        Assert.Empty(all.GetProperty("withheldReportTypes").EnumerateArray());

        // Reports readable, arrests not: the reader's agency's incident is listed, and arrests are named as withheld.
        var noArrests = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noArrests, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.ArrestRead).ToArray());
        using var incidentsOnly = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noArrests));
        var ownIncident = await LinkToNewIncidentAsync(incidentsOnly, noArrests, item);
        var partial = await JsonAsync(await incidentsOnly.GetAsync($"/api/v1/property/{item}/reports"));
        Assert.Equal(ownIncident, Assert.Single(partial.GetProperty("involvements").EnumerateArray()).GetProperty("ownerId").GetGuid());
        Assert.Equal(["Arrest"], partial.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));

        // No report type at all: the entries are withheld (null), never an empty list, and every type is named.
        var noReports = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noReports, RoleNames.Officer, RolePermissions.For(RoleNames.Officer)
            .Where(p => p is not Permissions.IncidentRead and not Permissions.ArrestRead and not Permissions.CitationRead).ToArray());
        using var neither = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noReports));
        var none = await JsonAsync(await neither.GetAsync($"/api/v1/property/{item}/reports"));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("involvements").ValueKind);
        Assert.Equal(["Incident", "Arrest", "Citation"], none.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));

        // An item out of reach is still a 404, withheld types or not.
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await neither.GetAsync($"/api/v1/property/{Guid.NewGuid()}/reports"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task AReportTypeWhoseModuleTheAgencySwitchedOff_IsWithheld_AndTheSessionSaysWhy()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var item = await CreateItemAsync(officer, Unique("Asus"), Serial());
        var incident = await LinkToNewIncidentAsync(officer, agency, item);

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}",
            new { enabled = false, expectedVersion = 0 })).StatusCode);

        // The officer's roles read citations; the agency's choice withholds them, and the list still has the incident.
        var reports = await JsonAsync(await officer.GetAsync($"/api/v1/property/{item}/reports"));
        Assert.Equal(incident, Assert.Single(reports.GetProperty("involvements").EnumerateArray()).GetProperty("ownerId").GetGuid());
        Assert.Equal(["Citation"], reports.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));
        // The screen tells the cause from the session, which names the same module as switched off.
        var me = await JsonAsync(await officer.GetAsync("/api/v1/auth/me"));
        Assert.Contains(me.GetProperty("switchedOffModules").EnumerateArray(),
            m => m.GetProperty("key").GetString() == ModuleCatalog.Citations);
    }

    [Fact]
    public async Task WithoutRecordsRead_TheReportsAreRefused_BeforeTheItemIsLookedUp()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var item = await CreateItemAsync(officer, Unique("Acer"), Serial());

        var noRecords = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noRecords, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.RecordsRead).ToArray());
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noRecords));

        // The item itself is readable; its reports are refused, and an id that names no item gets the same refusal.
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/v1/property/{item}")).StatusCode);
        var refused = await Problem.ReadAsync(await reader.GetAsync($"/api/v1/property/{item}/reports"), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(refused));
        var unknown = await Problem.ReadAsync(await reader.GetAsync($"/api/v1/property/{Guid.NewGuid()}/reports"), HttpStatusCode.Forbidden);
        Assert.Equal(Problem.WithoutTrace(refused.GetRawText()), Problem.WithoutTrace(unknown.GetRawText()));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesThePropertyRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/property", "/api/v1/property/{id}", "/api/v1/property/{id}/cross-references", "/api/v1/property/{id}/reports",
            "/api/v1/property/matches", "/api/v1/property/serial-search", "/api/v1/property/{id}/restore",
            "/api/v1/property/{id}/lock", "/api/v1/property/{id}/lock/renew", "/api/v1/property/{id}/lock/take-over",
            "/api/v1/incidents/{id}/property", "/api/v1/incidents/{id}/property/{involvementId}",
            "/api/v1/incidents/{id}/property/{involvementId}/role", "/api/v1/incidents/{id}/property/{involvementId}/refresh",
        })
        {
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }

        Assert.True(paths.GetProperty("/api/v1/property").GetProperty("post").GetProperty("responses").TryGetProperty("201", out _));
        Assert.True(paths.GetProperty("/api/v1/property/{id}/lock").TryGetProperty("get", out _));
    }

    /// <summary>
    /// The item's lock read answers what a lock refusal answers (who holds it, whether the caller may take it over, and
    /// for the user it was taken from, who took it) and changes nothing; a takeover sent for a holder who no longer holds
    /// the lock is a conflict and moves nothing (1.25 PR 7, as for the other lockable records).
    /// </summary>
    [Fact]
    public async Task TheLockRead_AndATakeoverForTheHolderShown()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        var firstAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        var secondAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(holderAccount);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var first = await host.SignedInAsync(firstAccount);
        using var second = await host.SignedInAsync(secondAccount);
        var id = await CreatePropertyItemAsync(holder);
        var path = $"/api/v1/property/{id}";

        var free = await JsonAsync(await first.GetAsync($"{path}/lock"));
        Assert.False(free.GetProperty("isLocked").GetBoolean());
        Assert.False(free.GetProperty("canTakeOver").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{path}/lock")).StatusCode);
        var lockTrail = await host.LockAuditCountAsync(id);
        var seen = await JsonAsync(await first.GetAsync($"{path}/lock"));
        Assert.Equal(holderAccount.UserId, seen.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(seen.GetProperty("canTakeOver").GetBoolean());
        Assert.False((await JsonAsync(await officer.GetAsync($"{path}/lock"))).GetProperty("canTakeOver").GetBoolean());
        Assert.Equal(lockTrail, await host.LockAuditCountAsync(id));

        // The second supervisor takes it over before the first, who was shown the officer, sends theirs.
        Assert.Equal(HttpStatusCode.NoContent, (await second.PostAsync($"{path}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = holderAccount.UserId })).StatusCode);
        var conflict = await Problem.ReadAsync(await first.PostAsync($"{path}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = holderAccount.UserId }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.takeover.conflict", Problem.Code(conflict));
        Assert.Equal(secondAccount.UserId, (await JsonAsync(await first.GetAsync(path))).GetProperty("lockedByUserId").GetGuid());

        var taken = await JsonAsync(await holder.GetAsync($"{path}/lock"));
        Assert.Equal(secondAccount.UserId, taken.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.Equal("Records review", taken.GetProperty("takenOver").GetProperty("reason").GetString());

        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await first.PostAsync($"{path}/lock/take-over",
            new { reason = "Records review", expectedHolderUserId = Guid.Empty }), HttpStatusCode.BadRequest)));
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync($"/api/v1/property/{Guid.NewGuid()}/lock")).StatusCode);
    }

    [Fact]
    public async Task ABodyThatWouldClearOrLoosenSilently_IsRefused_AndABadIdInTheBody_Is422NotTheRoutes404()
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(client);
        var item = await CreateItemAsync(client, Unique("Bose"), Serial());
        var involvement = (await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = stolen, facts = new { value = 300 } }), HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();

        // Facts sent flat (or not at all) are a 400, not a save that clears every fact.
        var flat = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}",
            new { value = 900 }), HttpStatusCode.BadRequest);
        Assert.True(flat.GetProperty("errors").TryGetProperty("Facts", out _), flat.GetRawText());
        var entry = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal(300, entry.GetProperty("value").GetInt64());

        // An id in the body that is not there is the body's fault: a 422, while the incident and the entry stand.
        foreach (var response in new[]
        {
            await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}", new { facts = new { locationId = Guid.NewGuid() } }),
            await client.PutAsync($"/api/v1/incidents/{incident}/property/{involvement}", new { facts = new { ownerNameId = Guid.NewGuid() } }),
            await client.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = Guid.NewGuid(), roleId = stolen }),
        })
        {
            Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity)));
        }
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.PostAsync(
            $"/api/v1/incidents/{Guid.NewGuid()}/property", new { propertyItemId = item, roleId = stolen }), HttpStatusCode.NotFound)));

        // A create or a save that leaves out isIdentifiable would share an item only its agency sees: required.
        var unsaidCreate = await Problem.ReadAsync(await client.PostAsync("/api/v1/property",
            new { details = new { propertyDescriptionCode = "20", serialNumberState = "None", description = "Cash" } }), HttpStatusCode.BadRequest);
        Assert.True(unsaidCreate.GetProperty("errors").TryGetProperty("Details.IsIdentifiable", out _), unsaidCreate.GetRawText());
        var unsaid = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/property/{item}",
            new { details = new { propertyDescriptionCode = "07", make = "Bose" } }), HttpStatusCode.BadRequest);
        Assert.True(unsaid.GetProperty("errors").TryGetProperty("Details.IsIdentifiable", out _), unsaid.GetRawText());
    }

    [Fact]
    public async Task ARepeatLink_IsStillTheCommand_SoARoleThatMayNotWriteRecordsIsRefused()
    {
        var agency = Guid.NewGuid();
        // The agency's supervisors may read records but not write them; its officers keep the defaults.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.RecordsWrite).ToArray());
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var item = await CreateItemAsync(officer, Unique("Canon"), Serial());
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = stolen }),
            HttpStatusCode.Created);

        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        Assert.Single((await JsonAsync(await reader.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());

        var repeat = await reader.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = stolen });
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(repeat, HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task ARoleWithoutPropertyRead_HoldsNoPropertyWrite_AndGetsNoIndexDataBack()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var serial = Serial();
        var existing = await CreateItemAsync(officer, Unique("Garmin"), serial);

        // D34 (roadmap 1.3 PR 6): a role stored with property.write and property.delete but not property.read holds neither,
        // so it neither creates, changes nor deletes an item, nor learns of a match.
        var noRead = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noRead, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.PropertyRead).ToArray());
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, noRead));

        var duplicate = await writer.PostAsync("/api/v1/property", Item("Garmin", serial));
        Assert.Equal(HttpStatusCode.Forbidden, duplicate.StatusCode);
        Assert.DoesNotContain(existing.ToString(), await duplicate.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.SaveAsync($"/api/v1/property/{existing}", Item("Garmin", serial, model: "Edge"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.DeleteAsync($"/api/v1/property/{existing}")).StatusCode);
        Assert.NotEqual("Edge", (await JsonAsync(await officer.GetAsync($"/api/v1/property/{existing}"))).GetProperty("model").GetString());
    }

    [Fact]
    public async Task AVehicleCodedItem_NamesItsVehicle_AndTheContractCarriesTheLinkAndASummary()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        var vehicle = await host.AddVehicleAsync(ApiTestHost.AgencyA, "1HGCM82633A004352");
        var marker = Unique("Driveway");

        var created = await JsonAsync(await client.PostAsync("/api/v1/property", new
        {
            details = new { propertyDescriptionCode = "03", isIdentifiable = true, serialNumberState = "Unknown", description = marker, vehicleId = vehicle },
        }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        var read = await JsonAsync(await client.GetAsync($"/api/v1/property/{id}"));
        Assert.Equal(vehicle, read.GetProperty("vehicleId").GetGuid());
        var summary = read.GetProperty("vehicle");
        Assert.Equal(vehicle, summary.GetProperty("id").GetGuid());
        Assert.True(summary.GetProperty("recordNumber").GetInt64() > 0);
        Assert.Equal(2003, summary.GetProperty("modelYear").GetInt32());
        Assert.Equal("HOND", summary.GetProperty("makeCode").GetString());
        Assert.Equal("Accord", summary.GetProperty("model").GetString());
        Assert.DoesNotContain("1HGCM82633A004352", read.GetRawText());

        var row = Assert.Single((await JsonAsync(await client.GetAsync("/api/v1/property?descriptionContains=" + Uri.EscapeDataString(marker))))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(vehicle, row.GetProperty("vehicleId").GetGuid());
        Assert.Equal("Accord", row.GetProperty("vehicle").GetProperty("model").GetString());

        // A non-vehicle item reads with both null.
        var laptop = await JsonAsync(await client.GetAsync($"/api/v1/property/{await CreateItemAsync(client, Unique("Asus"), Serial())}"));
        Assert.Equal(JsonValueKind.Null, laptop.GetProperty("vehicleId").ValueKind);
        Assert.Equal(JsonValueKind.Null, laptop.GetProperty("vehicle").ValueKind);
    }

    // The report's copy of a vehicle item holds the record's codes; the words come with it, for the sentences of a narrative.
    [Theory]
    [InlineData("TOYT", "BLU", null, "TOYOTA", "BLUE")]
    [InlineData("TOYT", "BLU", "WHI", "TOYOTA", "BLUE over WHITE")]
    [InlineData("ZZZZ", "ZZZ", null, null, null)]
    [InlineData(null, null, null, null, null)]
    public async Task AReportsVehicleItem_CarriesItsMakeAndColorInWords(string? make, string? color, string? second, string? makeWord, string? colorWord)
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var vehicle = await host.AddVehicleAsync(agency, "1HGCM82633A004352", makeCode: make, primaryColorCode: color, secondaryColorCode: second);
        var item = (await JsonAsync(await client.PostAsync("/api/v1/property", Truck(vehicle)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var incident = await CreateIncidentAsync(client);
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = stolen }),
            HttpStatusCode.Created);

        var copy = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());

        var words = copy.GetProperty("vehicleWords");
        Assert.Equal(makeWord, words.GetProperty("make").GetString());
        Assert.Equal(colorWord, words.GetProperty("color").GetString());
    }

    [Theory]
    [InlineData("Black")]
    [InlineData("RED/WHITE")]
    public async Task AVehicleWithNoColor_LeavesTheItemsOwnAsTyped(string typed)
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var vehicle = await host.AddVehicleAsync(agency, "1HGCM82633A004352");
        var item = (await JsonAsync(await client.PostAsync("/api/v1/property", new
        {
            details = new { propertyDescriptionCode = "37", isIdentifiable = true, serialNumberState = "Unknown", color = typed, vehicleId = vehicle },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var incident = await CreateIncidentAsync(client);
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = stolen }),
            HttpStatusCode.Created);

        var copy = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());

        Assert.Equal(typed, copy.GetProperty("vehicleWords").GetProperty("color").GetString());

        // An item that is no copy of a vehicle record is sent no words, so what was typed of it stands.
        var laptop = await CreateItemAsync(client, Unique("Asus"), Serial());
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = laptop, roleId = stolen }),
            HttpStatusCode.Created);
        var rows = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, rows.Single(r => r.GetProperty("propertyItemId").GetGuid() == laptop).GetProperty("vehicleWords").ValueKind);
    }

    [Fact]
    public async Task AVehicleOutOfReach_Is422_AndTheVehiclesFactsOnTheItem_Are400OnTheirFields()
    {
        using var clientA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var clientB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var unidentified = await host.AddVehicleAsync(ApiTestHost.AgencyA, vin: null);
        var vehicle = await host.AddVehicleAsync(ApiTestHost.AgencyA, "1G1ZT53826F109149");
        object Car(Guid? vehicleId, bool identifiable = true, string? make = null, string? serial = null) => new
        {
            details = new
            {
                propertyDescriptionCode = "37",
                isIdentifiable = identifiable,
                serialNumberState = serial is null ? "Unknown" : "Known",
                serialNumber = serial,
                make,
                vehicleId,
            },
        };

        // Another agency's vehicle with no identifier, and one that is not there: the body's fault, never the route's.
        var item = (await JsonAsync(await clientB.PostAsync("/api/v1/property", Car(null)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        foreach (var response in new[]
        {
            await clientB.PostAsync("/api/v1/property", Car(unidentified, identifiable: false)),
            await clientB.PostAsync("/api/v1/property", Car(Guid.NewGuid())),
            await clientB.SaveAsync($"/api/v1/property/{item}", Car(unidentified, identifiable: false)),
            await clientB.SaveAsync($"/api/v1/property/{item}", Car(Guid.NewGuid())),
        })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("refused", Problem.Code(problem));
            Assert.Contains("Vehicle record not found.", problem.GetProperty("detail").GetString());
        }
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync($"/api/v1/property/{item}")).StatusCode);

        // One fact, one place: the item that names a vehicle takes no make or VIN of its own.
        var facts = await Problem.ReadAsync(await clientA.PostAsync("/api/v1/property", Car(vehicle, make: "Chevrolet", serial: "1G1ZT53826F109149")),
            HttpStatusCode.BadRequest);
        Assert.True(facts.GetProperty("errors").TryGetProperty("Details.Make", out _), facts.GetRawText());
        Assert.True(facts.GetProperty("errors").TryGetProperty("Details.SerialNumberState", out _), facts.GetRawText());
        Assert.DoesNotContain("1G1ZT53826F109149", facts.GetRawText());

        // A new vehicle-coded item that names no vehicle takes no serial.
        var vin = await Problem.ReadAsync(await clientA.PostAsync("/api/v1/property", Car(null, serial: "HULL12345")), HttpStatusCode.BadRequest);
        Assert.True(vin.GetProperty("errors").TryGetProperty("Details.SerialNumberState", out _), vin.GetRawText());
        Assert.DoesNotContain("HULL12345", vin.GetRawText());

        // A shared item cannot name a vehicle only its agency can see.
        var shared = await Problem.ReadAsync(await clientA.PostAsync("/api/v1/property", Car(unidentified)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("refused", Problem.Code(shared));
    }

    private static object Truck(Guid? vehicleId, string? description = null, string? make = null) => new
    {
        details = new { propertyDescriptionCode = "37", isIdentifiable = true, serialNumberState = "Unknown", description, make, vehicleId },
    };

    private const string WithheldVehicleMessage =
        "This item names a vehicle record you can't see, so the vehicle it names, its description, make, model and numbers "
        + "can only be changed by someone who can.";

    [Fact]
    public async Task WithoutVehicleRead_TheLinkAndTheReportsVehicleNumbersAreWithheld_AndWhatTheLinkGovernsIs422()
    {
        var agency = Guid.NewGuid();
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.VehicleRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        const string vin = "1HGCM82633A004352";
        var vehicle = await host.AddVehicleAsync(agency, vin);
        var item = (await JsonAsync(await officer.PostAsync("/api/v1/property", Truck(vehicle, "Grey pickup")), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var incident = await CreateIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = stolen }),
            HttpStatusCode.Created);

        // The officer, who may read vehicles, sees the link and the report's copy whole.
        Assert.False((await JsonAsync(await officer.GetAsync($"/api/v1/property/{item}"))).GetProperty("vehicleWithheld").GetBoolean());
        var full = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.Equal(vin, full.GetProperty("serialNumberAsMarked").GetString());
        Assert.False(full.GetProperty("vehicleWithheld").GetBoolean());

        // The reader without vehicle.read: told only that the item names a vehicle they cannot see.
        var read = await JsonAsync(await reader.GetAsync($"/api/v1/property/{item}"));
        Assert.True(read.GetProperty("vehicleWithheld").GetBoolean());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("vehicleId").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("vehicle").ValueKind);
        var copy = Assert.Single((await JsonAsync(await reader.GetAsync($"/api/v1/incidents/{incident}/property"))).EnumerateArray());
        Assert.True(copy.GetProperty("vehicleWithheld").GetBoolean());
        Assert.Equal("Unknown", copy.GetProperty("serialNumberState").GetString());
        Assert.Equal(JsonValueKind.Null, copy.GetProperty("serialNumberAsMarked").ValueKind);
        Assert.Equal(JsonValueKind.Null, copy.GetProperty("make").ValueKind);
        Assert.DoesNotContain(vin, copy.GetRawText());
        Assert.Equal(JsonValueKind.Null, copy.GetProperty("vehicleWords").ValueKind);

        var refused = await Problem.ReadAsync(await reader.SaveAsync($"/api/v1/property/{item}", Truck(null, make: "Honda")),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("refused", Problem.Code(refused));
        Assert.Equal(WithheldVehicleMessage, refused.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.OK, (await reader.SaveAsync($"/api/v1/property/{item}", Truck(null, "Grey pickup, dented tailgate"))).StatusCode);

        var kept = await JsonAsync(await officer.GetAsync($"/api/v1/property/{item}"));
        Assert.Equal(vehicle, kept.GetProperty("vehicleId").GetGuid());
        Assert.Equal("Grey pickup, dented tailgate", kept.GetProperty("description").GetString());
    }

    [Fact]
    public async Task AVehicleOnlyItsAgencyCanSee_IsWithheldFromAnotherAgency_WhichCannotClearOrChangeWhatItGoverns()
    {
        using var clientA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA));
        using var clientB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var vehicle = await host.AddVehicleAsync(ApiTestHost.AgencyA, "JH4KA7566MC012345");
        var item = (await JsonAsync(await clientA.PostAsync("/api/v1/property", Truck(vehicle)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await host.MakeVehicleUnidentifiedAsync(vehicle);

        var seen = await JsonAsync(await clientB.GetAsync($"/api/v1/property/{item}"));
        Assert.True(seen.GetProperty("vehicleWithheld").GetBoolean());
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("vehicleId").ValueKind);
        Assert.DoesNotContain(vehicle.ToString(), seen.GetRawText());

        var refused = await Problem.ReadAsync(await clientB.SaveAsync($"/api/v1/property/{item}", Truck(null, make: "Acura")),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal(WithheldVehicleMessage, refused.GetProperty("detail").GetString());
        Assert.DoesNotContain(vehicle.ToString(), refused.GetRawText());
        Assert.Equal(HttpStatusCode.OK, (await clientB.SaveAsync($"/api/v1/property/{item}", Truck(null, "Seen on Elm St"))).StatusCode);

        var own = await JsonAsync(await clientA.GetAsync($"/api/v1/property/{item}"));
        Assert.Equal(vehicle, own.GetProperty("vehicleId").GetGuid());
        Assert.False(own.GetProperty("vehicleWithheld").GetBoolean());
    }

    /// <summary>A new incident of the client's agency with the item on it, as evidence; the incident's id.</summary>
    private async Task<Guid> LinkToNewIncidentAsync(ApiClient client, Guid agency, Guid item)
    {
        var incident = await CreateIncidentAsync(client);
        var evidence = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "EVIDENCE", "Evidence");
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = item, roleId = evidence }),
            HttpStatusCode.Created);
        return incident;
    }

    private static string Unique(string text) => $"{text} {Guid.NewGuid():N}"[..(text.Length + 9)];

    /// <summary>A serial number unique to the test: letters and digits, 14 of them.</summary>
    private static string Serial() => $"SN{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    /// <summary>A computer (NIBRS 07) with a known serial, as a create or save body.</summary>
    private static object Item(string make, string serial, string? model = null, string? color = null, string? description = null,
        Guid[]? reviewed = null, string? reason = null) => new
    {
        details = new
        {
            propertyDescriptionCode = "07",
            isIdentifiable = true,
            make,
            model,
            color,
            description,
            serialNumberState = "Known",
            serialNumber = serial,
        },
        reviewedMatchItemIds = reviewed,
        notDuplicateReason = reason,
    };

    private static async Task<Guid> CreateItemAsync(ApiClient client, string make, string serial, string? model = null, string? description = null) =>
        (await JsonAsync(await client.PostAsync("/api/v1/property", Item(make, serial, model, description: description)), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
}

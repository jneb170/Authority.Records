using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Record versions (roadmap 1.25 PR 5): every record answer carries the version of the record's content, a save
/// sends back the version it read (required since 1.25 cleanup B: without one, a 400 naming <c>ExpectedVersion</c>), and a
/// save over a newer one is a 409 <c>concurrency</c>. The version moves when the
/// record's content is saved (and with what the save keeps beside it: an incident's charges, an arrest's links), never
/// for a lock step, a read-model rebuild or a replay of the stored events.
/// </summary>
public sealed class RecordVersionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    public static TheoryData<string> Areas => new() { "incidents", "arrests", "citations", "names", "locations", "narratives" };

    [Theory]
    [MemberData(nameof(Areas))]
    public async Task TheVersion_MovesWithASave_NotWithTheLock_AndAStaleSaveIsRefused(string area)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var record = await CreateAsync(officer, area);
        var path = $"/api/v1/{area}/{record.Id}";

        var original = await VersionAsync(officer, path);
        Assert.NotEqual(Guid.Empty, original);

        // Lock steps change the lock, not the record: acquire, renew, take over, release, acquire again.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);
        Assert.Equal(original, await VersionAsync(officer, path));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock/renew")).StatusCode);
        Assert.Equal(original, await VersionAsync(officer, path));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{path}/lock/take-over", new { reason = "Records review" })).StatusCode);
        Assert.Equal(original, await VersionAsync(officer, path));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"{path}/lock")).StatusCode);
        Assert.Equal(original, await VersionAsync(officer, path));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);

        // A save with the version it read: saved, and the answer carries the new version, the one a read gives.
        var saved = await JsonAsync(await officer.PutAsync(path, record.Save("First edit", original)));
        var afterSave = saved.GetProperty("version").GetGuid();
        Assert.NotEqual(original, afterSave);
        Assert.Equal(afterSave, await VersionAsync(officer, path));

        // The same version again is now stale: refused, and nothing changes.
        var stale = await Problem.ReadAsync(await officer.PutAsync(path, record.Save("Stale edit", original)), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        Assert.Equal(afterSave, await VersionAsync(officer, path));
        Assert.DoesNotContain("Stale edit", (await officer.GetAsync(path)).Content.ReadAsStringAsync().Result);

        // A save that sends no version is refused, naming the field (1.25 cleanup B: required since every client sends it),
        // and nothing changes.
        var missing = await Problem.ReadAsync(await officer.PutAsync(path, record.Save("Unversioned edit", null)), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));
        Assert.True(missing.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
        Assert.Equal(afterSave, await VersionAsync(officer, path));
        Assert.DoesNotContain("Unversioned edit", (await officer.GetAsync(path)).Content.ReadAsStringAsync().Result);

        // A list carries the same version as a read.
        var listed = await ListedVersionAsync(officer, area, record);
        Assert.Equal(await VersionAsync(officer, path), listed);
    }

    [Fact]
    public async Task AnIncidentsSegmentsAndEntries_AnswerItsVersion_AndASaveOfOneOverANewerVersionIs409()
    {
        // Roadmap 1.27 follow-up: a NIBRS victim or offender and a person's, vehicle's or property item's entry have no
        // version of their own; each is read with the incident's, and a save that sends it back over a newer one is refused,
        // as after a victim's pseudonym is withdrawn. Here the incident's own save moves it.
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "V", "Victim");
        var stolen = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "7", "Stolen");
        var involved = await host.AddPicklistItemAsync(agency, PicklistTypes.VehicleInvolvementRole, "Involved", "Involved");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer, "Entries carry the incident's version");
        var path = $"/api/v1/incidents/{id}";
        var nibrs = $"{path}/nibrs";
        await JsonAsync(await officer.PostAsync($"{nibrs}/offenses", new
        {
            offenseCode = "120",
            details = new
            {
                attemptedCompleted = "C", offenderSuspectedOfUsing = new[] { "N" }, biasMotivations = new[] { "88" }, locationType = "13",
                weapons = new[] { new { code = "12" } },
            },
        }), HttpStatusCode.Created);
        var victim = (await JsonAsync(await officer.PostAsync($"{nibrs}/victims", new { victimType = "I", offenseCodes = new[] { "120" }, age = "41" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var offender = (await JsonAsync(await officer.PostAsync($"{nibrs}/offenders", new { age = "30" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var person = (await JsonAsync(await officer.PostAsync($"{path}/persons", new { nameId = await CreatePersonAsync(officer), roleId = victimRole }),
            HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();
        var property = (await JsonAsync(await officer.PostAsync($"{path}/property",
                new { propertyItemId = await CreatePropertyItemAsync(officer), roleId = stolen }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();
        var vehicle = (await JsonAsync(await officer.PostAsync($"{path}/vehicles",
                new { vehicleId = await VehicleApiTests.CreateVehicleAsync(officer, VehicleApiTests.NewVin()), roleId = involved }),
                HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();

        // Every entry answers the incident's version as the incident read gives it.
        var version = await VersionAsync(officer, path);
        async Task<IReadOnlyList<Guid>> EntryVersionsAsync()
        {
            var view = await JsonAsync(await officer.GetAsync(nibrs));
            return
            [
                view.GetProperty("victims")[0].GetProperty("incidentVersion").GetGuid(),
                view.GetProperty("offenders")[0].GetProperty("incidentVersion").GetGuid(),
                (await JsonAsync(await officer.GetAsync($"{path}/persons"))).GetProperty("people")[0].GetProperty("incidentVersion").GetGuid(),
                (await JsonAsync(await officer.GetAsync($"{path}/property")))[0].GetProperty("incidentVersion").GetGuid(),
                (await JsonAsync(await officer.GetAsync($"{path}/vehicles"))).GetProperty("vehicles")[0].GetProperty("incidentVersion").GetGuid(),
            ];
        }
        Assert.All(await EntryVersionsAsync(), v => Assert.Equal(version, v));

        // The incident's own save moves it.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);
        var incidentNum = (await JsonAsync(await officer.GetAsync(path))).GetProperty("details").GetProperty("incidentNum").GetString();
        var newer = (await JsonAsync(await officer.PutAsync(path, new { incidentNum, description = "Saved meanwhile", expectedVersion = version })))
            .GetProperty("version").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/lock")).StatusCode);
        Assert.All(await EntryVersionsAsync(), v => Assert.Equal(newer, v));

        // Each save sent with the version read before it is refused, and changes nothing.
        var saves = new (string Url, Func<Guid?, object> Body)[]
        {
            ($"{nibrs}/victims/{victim}", v => new { details = new { victimType = "I", offenseCodes = new[] { "120" }, age = "42" }, expectedVersion = v }),
            ($"{nibrs}/offenders/{offender}", v => new { details = new { age = "31" }, expectedVersion = v }),
            ($"{path}/persons/{person}", v => new { roleId = victimRole, statementTaken = true, expectedVersion = v }),
            ($"{path}/property/{property}", v => new { facts = new { value = 900 }, expectedVersion = v }),
            ($"{path}/vehicles/{vehicle}", v => new { facts = new { noPlateSeen = true, damage = "Dented" }, expectedVersion = v }),
        };
        foreach (var (url, body) in saves)
        {
            var refused = await Problem.ReadAsync(await officer.PutAsync(url, body(version)), HttpStatusCode.Conflict);
            Assert.True(Problem.Code(refused) == "concurrency", $"{url}: {refused.GetRawText()}");
        }
        var view = await JsonAsync(await officer.GetAsync(nibrs));
        Assert.Equal("41", view.GetProperty("victims")[0].GetProperty("details").GetProperty("age").GetString());
        Assert.Equal("30", view.GetProperty("offenders")[0].GetProperty("details").GetProperty("age").GetString());
        Assert.Equal(JsonValueKind.Null,
            (await JsonAsync(await officer.GetAsync($"{path}/property")))[0].GetProperty("value").ValueKind);

        // With the newer version each is saved, and none moves the incident's version for the next; with none, unchecked.
        foreach (var (url, body) in saves)
        {
            var response = await officer.PutAsync(url, body(newer));
            Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
        Assert.Equal(newer, await VersionAsync(officer, path));
        var unchecked_ = await officer.PutAsync(saves[0].Url, saves[0].Body(null));
        Assert.True(unchecked_.IsSuccessStatusCode, await unchecked_.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ChangingAnIncidentsCharges_MovesItsVersion()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var chargeId = await host.AddChargeAsync(agency);
        var id = await CreateIncidentAsync(officer, "Charges only");
        var incident = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"));
        var before = incident.GetProperty("version").GetGuid();
        var details = incident.GetProperty("details");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        // The same fields, one charge more: only the charge links change.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = details.GetProperty("incidentNum").GetString(),
            description = details.GetProperty("description").GetString(),
            chargeIdsToAdd = new[] { chargeId },
            expectedVersion = before,
        }));

        Assert.NotEqual(before, saved.GetProperty("version").GetGuid());
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/charges"))).EnumerateArray());
    }

    [Fact]
    public async Task LinkingAnIncidentToAnArrest_MovesTheArrestsVersion_AndATransitionAnswersTheNewOne()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        var incidentId = await CreateIncidentAsync(officer);
        var arrest = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);

        // The same fields, one incident more: only the link table changes.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId,
            arrestedAt = arrest.GetProperty("arrestedAt").GetString(),
            incidentIdsToAdd = new[] { incidentId },
            expectedVersion = arrest.GetProperty("version").GetGuid(),
        }));
        var linked = saved.GetProperty("version").GetGuid();
        Assert.NotEqual(arrest.GetProperty("version").GetGuid(), linked);

        var opened = await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"));
        Assert.NotEqual(linked, opened.GetProperty("version").GetGuid());
        Assert.Equal(opened.GetProperty("version").GetGuid(), await VersionAsync(officer, $"/api/v1/arrests/{id}"));
    }

    [Fact]
    public async Task AnArrestSaveThatChangesNothing_KeepsItsVersion()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        var arrest = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        var version = arrest.GetProperty("version").GetGuid();

        // The fields as read, no link or charge added or removed, the snapshot refreshed from the same name.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/arrests/{id}", new
        {
            nameId,
            arrestedAt = arrest.GetProperty("arrestedAt").GetString(),
            arrestNum = arrest.GetProperty("arrestNum").GetString(),
            expectedVersion = version,
        }));

        Assert.Equal(version, saved.GetProperty("version").GetGuid());
    }

    [Fact]
    public async Task AStaleNameSave_IsRefusedAsStale_BeforeItIsSentToReviewMatches()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var last = $"Okafor{Guid.NewGuid():N}";
        await JsonAsync(await officer.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = last, firstName = "Chidi", dateOfBirth = "1985-06-07" }), HttpStatusCode.Created);
        var id = await CreatePersonAsync(officer);
        var path = $"/api/v1/names/{id}";
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);
        var stale = await VersionAsync(officer, path);
        await JsonAsync(await officer.PutAsync(path, new { nameType = "Person", lastOrBusinessName = $"Other{Guid.NewGuid():N}", firstName = "Pat", expectedVersion = stale }));

        // A save from the older version that would also match the other name: the version is what it hears about,
        // not the matches, which it would review only to be refused afterwards.
        var problem = await Problem.ReadAsync(await officer.PutAsync(path,
            new { nameType = "Person", lastOrBusinessName = last, firstName = "Chidi", dateOfBirth = "1985-06-07", expectedVersion = stale }), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(problem));
    }

    [Fact]
    public async Task ARebuildOfTheReadModels_AndAReplayOfTheStoredEvents_LeaveEveryVersionAsItWas()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var records = new List<(string Path, Guid Version)>();
        foreach (var area in Areas)
        {
            var record = await CreateAsync(officer, area);
            var path = $"/api/v1/{area}/{record.Id}";
            Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);
            var saved = await JsonAsync(await officer.PutAsync(path, record.Save("Before the rebuild", await VersionAsync(officer, path))));
            Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/lock")).StatusCode);
            records.Add((path, saved.GetProperty("version").GetGuid()));
        }

        await host.RebuildReadModelsAsync(agency);
        foreach (var (path, version) in records)
            Assert.Equal(version, await VersionAsync(officer, path));

        Assert.True(await host.ReplayOutboxAsync() > 0);
        foreach (var (path, version) in records)
            Assert.Equal(version, await VersionAsync(officer, path));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheVersionOnEveryRecord_AndTheExpectedVersionOnEverySave()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var schemas = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("components").GetProperty("schemas");

        foreach (var dto in new[] { "IncidentDto", "ArrestDto", "CitationDto", "NameDto", "LocationDto", "NarrativeDto", "PropertyItemDto" })
            Assert.True(schemas.GetProperty(dto).GetProperty("properties").TryGetProperty("version", out _), dto);
        foreach (var request in new[] { "UpdateIncidentRequest", "UpdateArrestRequest", "UpdateCitationRequest", "UpdateNameRequest", "UpdateLocationRequest", "UpdateNarrativeRequest", "UpdatePropertyItemRequest" })
            Assert.True(schemas.GetProperty(request).GetProperty("properties").TryGetProperty("expectedVersion", out _), request);
        // An incident's entries carry its version, and their saves send it back (roadmap 1.27 follow-up).
        foreach (var dto in new[] { "IncidentVictimDto", "IncidentOffenderDto", "ReportPersonDto", "ReportPropertyDto", "ReportVehicleDto" })
            Assert.True(schemas.GetProperty(dto).GetProperty("properties").TryGetProperty("incidentVersion", out _), dto);
        foreach (var request in new[] { "SaveIncidentVictimRequest", "SaveIncidentOffenderRequest", "UpdateReportPersonRequest", "UpdateReportPropertyRequest", "UpdateReportVehicleRequest" })
            Assert.True(schemas.GetProperty(request).GetProperty("properties").TryGetProperty("expectedVersion", out _), request);
    }

    [Fact]
    public async Task ARowLeftBehind_IsGivenAVersionThatMatchesNothing_SoASaveMadeFromItIsRefused()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var lastName = $"Behind{Guid.NewGuid():N}";
        var id = await CreatePersonAsync(officer, lastName);
        var path = $"/api/v1/names/{id}";
        var first = await VersionAsync(officer, path);

        // Another save commits and its projection has not run yet: the list and the detail still show the older name.
        var newer = $"Newer{Guid.NewGuid():N}";
        var recordsVersion = await host.SaveNameWithoutProjectingAsync(id, newer);
        var behind = await JsonAsync(await officer.GetAsync(path));
        Assert.Equal(lastName, behind.GetProperty("lastOrBusinessName").GetString());
        // The older content goes out with a version that is neither the record's current one (a save made from this
        // read would pass the check and write the older content over the newer save) nor the one the edit began with
        // (a page that compares the two would take the record for unchanged). The list says the same.
        var behindVersion = behind.GetProperty("version").GetGuid();
        Assert.NotEqual(recordsVersion, behindVersion);
        Assert.NotEqual(first, behindVersion);
        Assert.NotEqual(Guid.Empty, behindVersion);
        var listed = (await JsonAsync(await officer.GetAsync($"/api/v1/names?nameContains={lastName}"))).GetProperty("items")
            .EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id).GetProperty("version").GetGuid();
        Assert.NotEqual(recordsVersion, listed);
        Assert.NotEqual(first, listed);

        // So a save made from that read is refused, with the version it carried and with the one the edit began with.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);
        foreach (var stale in new[] { behindVersion, first })
        {
            var refused = await Problem.ReadAsync(
                await officer.PutAsync(path, new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Stale", expectedVersion = stale }),
                HttpStatusCode.Conflict);
            Assert.Equal("concurrency", Problem.Code(refused));
        }

        // Taking the lock projected the name again: a read now carries the newer content with the record's version,
        // and a save made from it goes through.
        var current = await JsonAsync(await officer.GetAsync(path));
        Assert.Equal(newer, current.GetProperty("lastOrBusinessName").GetString());
        Assert.Equal(recordsVersion, current.GetProperty("version").GetGuid());
        var saved = await JsonAsync(await officer.PutAsync(path, new { nameType = "Person", lastOrBusinessName = newer, firstName = "Fresh", expectedVersion = recordsVersion }));
        Assert.Equal("Fresh", saved.GetProperty("firstName").GetString());
    }

    [Fact]
    public async Task ARowFromBeforeRowsStoredTheVersion_IsGivenItsRecords()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreatePersonAsync(officer);
        var path = $"/api/v1/names/{id}";
        var version = await VersionAsync(officer, path);

        // As after the migration that added the column, before the name's next event or a rebuild fills it.
        await host.ClearNameRowVersionAsync(id);
        Assert.Equal(version, await VersionAsync(officer, path));
    }

    private static async Task<Guid> VersionAsync(ApiClient client, string path) =>
        (await JsonAsync(await client.GetAsync(path))).GetProperty("version").GetGuid();

    private sealed record Created(Guid Id, Func<string, Guid?, object> Save, Guid? IncidentId = null, string? Marker = null);

    /// <summary>A record of the area, and how a save of it is written (the text changes with each save).</summary>
    private static async Task<Created> CreateAsync(ApiClient client, string area)
    {
        switch (area)
        {
            case "incidents":
            {
                var id = await CreateIncidentAsync(client);
                var incidentNum = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();
                return new(id, (text, version) => new { incidentNum, description = text, expectedVersion = version });
            }
            case "arrests":
            {
                var nameId = await CreatePersonAsync(client);
                var id = await CreateArrestAsync(client, nameId);
                return new(id, (text, version) => new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestNum = text[..Math.Min(text.Length, 20)], expectedVersion = version });
            }
            case "citations":
            {
                var id = await CreateCitationAsync(client);
                var citationNum = (await JsonAsync(await client.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString();
                return new(id, (text, version) => new { description = text, issueDate = "2026-11-20T14:30:00", citationNum, expectedVersion = version });
            }
            case "names":
            {
                var lastName = $"Version{Guid.NewGuid():N}";
                var id = await CreatePersonAsync(client, lastName);
                return new(id, (text, version) => new { nameType = "Person", lastOrBusinessName = lastName, firstName = text[..Math.Min(text.Length, 20)], expectedVersion = version }, Marker: lastName);
            }
            case "locations":
            {
                var id = await CreateLocationAsync(client);
                return new(id, (text, version) => new { kind = "Address", streetAddress = $"Main {Guid.NewGuid():N}", city = "Plano", comments = text, expectedVersion = version });
            }
            default:
            {
                var incidentId = await CreateIncidentAsync(client);
                var narrative = await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incidentId}/narratives",
                    new { title = "Statement", content = "First text" }), HttpStatusCode.Created);
                return new(narrative.GetProperty("id").GetGuid(), (text, version) => new { title = "Statement", content = text, expectedVersion = version }, incidentId);
            }
        }
    }

    /// <summary>The record's version as its list shows it.</summary>
    private static async Task<Guid> ListedVersionAsync(ApiClient client, string area, Created record)
    {
        var (url, items) = area switch
        {
            "incidents" => ("/api/v1/incidents?pageSize=200", (Func<JsonElement, JsonElement>)(body => body.GetProperty("page").GetProperty("items"))),
            "arrests" => ("/api/v1/arrests?pageSize=200", body => body.GetProperty("items")),
            "citations" => ("/api/v1/citations?pageSize=200", body => body.GetProperty("items")),
            "names" => ($"/api/v1/names?nameContains={record.Marker}", body => body.GetProperty("items")),
            "locations" => ("/api/v1/locations?pageSize=200", body => body.GetProperty("items")),
            _ => ($"/api/v1/incidents/{record.IncidentId}/narratives", body => body),
        };
        var item = items(await JsonAsync(await client.GetAsync(url))).EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == record.Id);
        return item.GetProperty("version").GetGuid();
    }
}

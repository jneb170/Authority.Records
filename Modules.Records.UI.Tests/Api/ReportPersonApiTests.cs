using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 slice F, first part: the people on an incident over HTTP. Each route sends the request the incident page's
/// persons section sends; the routes name the incident, so an entry not on it is a 404, and an id in the body that is
/// not there a 422. Linking a name and refreshing the report's copy need name.read, as the page's picker and Refresh do.
/// </summary>
public sealed class ReportPersonApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task APerson_IsAdded_Changed_MovedToAnotherRole_Refreshed_AndRemoved()
    {
        var agency = Guid.NewGuid();
        var victim = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "V", "Victim");
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "W", "Witness");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var last = $"Person{Guid.NewGuid():N}"[..20];
        var nameId = await CreatePersonAsync(officer, last);
        var path = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/persons";

        Assert.Empty((await JsonAsync(await officer.GetAsync(path))).GetProperty("people").EnumerateArray());

        // A date of involvement is not taken: the page sends none, so the age follows the report's own date.
        var added = await JsonAsync(await officer.PostAsync(path, new { nameId, roleId = victim, involvedOn = "1900-01-01" }), HttpStatusCode.Created);
        var entry = added.GetProperty("involvementId").GetGuid();
        Assert.False(added.GetProperty("linkedToExisting").GetBoolean());

        // The same name in the same role again is the entry already there.
        var again = await JsonAsync(await officer.PostAsync(path, new { nameId, roleId = victim }));
        Assert.Equal((entry, true), (again.GetProperty("involvementId").GetGuid(), again.GetProperty("linkedToExisting").GetBoolean()));

        var person = Person(await JsonAsync(await officer.GetAsync(path)), entry);
        Assert.Equal(nameId, person.GetProperty("nameId").GetGuid());
        Assert.Equal("Victim", person.GetProperty("roleLabel").GetString());
        Assert.Equal(JsonValueKind.Null, person.GetProperty("involvedOn").ValueKind);
        Assert.StartsWith(last, person.GetProperty("snapshot").GetProperty("displayName").GetString());

        // The row saves in one go; the same role keeps the entry.
        var saved = await JsonAsync(await officer.PutAsync($"{path}/{entry}", new
        {
            roleId = victim, statementTaken = true, estimatedAgeLow = 20, estimatedAgeHigh = 30, descriptionAtTime = "Red jacket",
        }));
        Assert.Equal(entry, saved.GetProperty("involvementId").GetGuid());
        person = Person(await JsonAsync(await officer.GetAsync(path)), entry);
        Assert.True(person.GetProperty("statementTaken").GetBoolean());
        Assert.Equal((20, 30), (person.GetProperty("estimatedAgeLow").GetInt32(), person.GetProperty("estimatedAgeHigh").GetInt32()));
        Assert.Equal("Red jacket", person.GetProperty("descriptionAtTime").GetString());

        // A role change moves the person, with the rest, to a new entry.
        var moved = (await JsonAsync(await officer.PutAsync($"{path}/{entry}", new
        {
            roleId = witness, statementTaken = true, estimatedAgeLow = 20, estimatedAgeHigh = 30, descriptionAtTime = "Red jacket",
        }))).GetProperty("involvementId").GetGuid();
        Assert.NotEqual(entry, moved);
        var list = await JsonAsync(await officer.GetAsync(path));
        Assert.Equal(("Witness", "Red jacket"), (Person(list, moved).GetProperty("roleLabel").GetString(), Person(list, moved).GetProperty("descriptionAtTime").GetString()));
        Assert.DoesNotContain(list.GetProperty("people").EnumerateArray(), p => p.GetProperty("involvementId").GetGuid() == entry);
        await Problem.ReadAsync(await officer.PostAsync($"{path}/{entry}/refresh"), HttpStatusCode.NotFound);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/{moved}/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/{moved}")).StatusCode);
        Assert.Empty((await JsonAsync(await officer.GetAsync(path))).GetProperty("people").EnumerateArray());
        await Problem.ReadAsync(await officer.DeleteAsync($"{path}/{moved}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheRoutesNameTheIncident_AndTheBodysIdsAre422s()
    {
        var agency = Guid.NewGuid();
        var victim = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "V", "Victim");
        var someoneElses = await host.AddPicklistItemAsync(Guid.NewGuid(), PicklistTypes.NameInvolvementRole, "V", "Victim");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var nameId = await CreatePersonAsync(officer);
        var path = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/persons";
        var other = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/persons";
        var entry = (await JsonAsync(await officer.PostAsync(path, new { nameId, roleId = victim }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();

        // An incident not there, and an entry not on the incident the route names.
        var unknown = $"/api/v1/incidents/{Guid.NewGuid()}/persons";
        await Problem.ReadAsync(await officer.GetAsync(unknown), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.PostAsync(unknown, new { nameId, roleId = victim }), HttpStatusCode.NotFound);
        foreach (var refused in new[]
                 {
                     await officer.PutAsync($"{other}/{entry}", new { roleId = victim }),
                     await officer.PostAsync($"{other}/{entry}/refresh"),
                     await officer.DeleteAsync($"{other}/{entry}"),
                     await officer.DeleteAsync($"{path}/{Guid.NewGuid()}"),
                 })
            await Problem.ReadAsync(refused, HttpStatusCode.NotFound);
        Assert.Single((await JsonAsync(await officer.GetAsync(path))).GetProperty("people").EnumerateArray());

        // The body's ids: a name or role that is not there is a 422, a role left out a 400.
        await Problem.ReadAsync(await officer.PostAsync(other, new { nameId = Guid.NewGuid(), roleId = victim }), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await officer.PostAsync(other, new { nameId, roleId = someoneElses }), HttpStatusCode.UnprocessableEntity);
        Assert.Contains("RoleId", (await Problem.ReadAsync(await officer.PostAsync(other, new { nameId }), HttpStatusCode.BadRequest))
            .GetProperty("errors").EnumerateObject().Select(e => e.Name));
        await Problem.ReadAsync(await officer.PutAsync($"{path}/{entry}", new { roleId = someoneElses }), HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await JsonAsync(await officer.GetAsync(other))).GetProperty("people").EnumerateArray());

        // An archived incident keeps its people: none is added, changed or taken off.
        var archived = await CreateIncidentAsync(officer);
        var archivedPath = $"/api/v1/incidents/{archived}/persons";
        var kept = (await JsonAsync(await officer.PostAsync(archivedPath, new { nameId, roleId = victim }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();
        await host.SetIncidentStatusAsync(archived, RecordStatus.Archived);
        foreach (var refused in new[]
                 {
                     await officer.PostAsync(archivedPath, new { nameId = await CreatePersonAsync(officer), roleId = victim }),
                     await officer.PutAsync($"{archivedPath}/{kept}", new { roleId = victim, statementTaken = true }),
                     await officer.DeleteAsync($"{archivedPath}/{kept}"),
                 })
            Assert.Contains("archived", (await Problem.ReadAsync(refused, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());
        Assert.Single((await JsonAsync(await officer.GetAsync(archivedPath))).GetProperty("people").EnumerateArray());

        // A deleted incident has no persons section, though its people are still recorded on it.
        var deleted = await CreateIncidentAsync(officer);
        var deletedPath = $"/api/v1/incidents/{deleted}/persons";
        var onDeleted = (await JsonAsync(await officer.PostAsync(deletedPath, new { nameId, roleId = victim }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{deleted}")).StatusCode);
        foreach (var refused in new[]
                 {
                     await officer.GetAsync(deletedPath),
                     await officer.PostAsync(deletedPath, new { nameId, roleId = victim }),
                     await officer.PutAsync($"{deletedPath}/{onDeleted}", new { roleId = victim, statementTaken = true }),
                     await officer.PostAsync($"{deletedPath}/{onDeleted}/refresh"),
                     await officer.DeleteAsync($"{deletedPath}/{onDeleted}"),
                 })
            Assert.Contains("incident", (await Problem.ReadAsync(refused, HttpStatusCode.NotFound)).GetProperty("detail").GetString());
    }

    /// <summary>
    /// The commands' own permissions, and name.read for what copies the name record into the report: a role an agency
    /// edited to write records without reading names links no name and refreshes no copy, but still reads, changes and
    /// removes the people already there, as the page lets it.
    /// </summary>
    [Fact]
    public async Task ThePermissions_AndNameReadForWhatCopiesTheNameRecord()
    {
        var agency = Guid.NewGuid();
        const string withoutNameRead = RoleNames.Analyst;
        const string readerOnly = RoleNames.Command;
        await host.SetAgencyRolePermissionsAsync(agency, withoutNameRead,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.NameRead).ToArray());
        await host.SetAgencyRolePermissionsAsync(agency, readerOnly, [Permissions.RecordsRead, Permissions.IncidentRead, Permissions.NameRead]);
        var victim = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "V", "Victim");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(withoutNameRead, agency));
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(readerOnly, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var nameId = await CreatePersonAsync(officer);
        var otherName = await CreatePersonAsync(officer);
        var path = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/persons";
        var entry = (await JsonAsync(await officer.PostAsync(path, new { nameId, roleId = victim }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();

        Assert.Equal("Name record not found.", (await Problem.ReadAsync(await clerk.PostAsync(path, new { nameId = otherName, roleId = victim }),
            HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString()?.Split(" The record")[0]);
        Assert.Contains(Permissions.NameRead, (await Problem.ReadAsync(await clerk.PostAsync($"{path}/{entry}/refresh"), HttpStatusCode.Forbidden))
            .GetProperty("detail").GetString());
        await JsonAsync(await clerk.PutAsync($"{path}/{entry}", new { roleId = victim, statementTaken = false }));

        // Nor is such a role told what comes from the name index (as an arrest's answer withholds it): the report's own copy
        // of each person, but no record number of the index and no comparison with the record. A linked arrest's person
        // is its own copy, and one with no copy is left out rather than described from the index.
        var incidentId = Guid.Parse(path.Split('/')[4]);
        // The name record changes after the report's copy was taken: the officer is told, the clerk is not.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        await JsonAsync(await officer.PutAsync($"/api/v1/names/{nameId}/descriptors", new { effectiveDate = "2026-01-01", heightInches = 70 }));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        var arrestId = await CreateArrestAsync(officer, otherName, incidentId);
        var bare = await CreateArrestAsync(officer, nameId, incidentId);
        await host.RemoveArrestSnapshotAsync(bare);
        var seen = await JsonAsync(await clerk.GetAsync(path));
        var row = Assert.Single(seen.GetProperty("people").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("nameRecordNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("snapshot").GetProperty("sourceNameRecordNumber").ValueKind);
        Assert.False(row.GetProperty("nameRecordDiffers").GetBoolean());
        var arrestee = Assert.Single(seen.GetProperty("arrestees").EnumerateArray());
        Assert.Equal(arrestId, arrestee.GetProperty("recordId").GetGuid());
        Assert.Equal(JsonValueKind.Null, arrestee.GetProperty("nameRecordNumber").ValueKind);

        var full = await JsonAsync(await officer.GetAsync(path));
        var fullRow = Assert.Single(full.GetProperty("people").EnumerateArray());
        Assert.Equal(JsonValueKind.Number, fullRow.GetProperty("nameRecordNumber").ValueKind);
        Assert.True(fullRow.GetProperty("nameRecordDiffers").GetBoolean());
        Assert.Equal(2, full.GetProperty("arrestees").GetArrayLength());
        Assert.All(full.GetProperty("arrestees").EnumerateArray(), a => Assert.Equal(JsonValueKind.Number, a.GetProperty("nameRecordNumber").ValueKind));

        // A reader changes nothing; another agency's incident is not there.
        Assert.Single((await JsonAsync(await reader.GetAsync(path))).GetProperty("people").EnumerateArray());
        await Problem.ReadAsync(await reader.PostAsync(path, new { nameId = otherName, roleId = victim }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await reader.DeleteAsync($"{path}/{entry}"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await elsewhere.GetAsync(path), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await elsewhere.DeleteAsync($"{path}/{entry}"), HttpStatusCode.NotFound);

        officer.AntiforgeryToken = null;
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync(path, new { nameId = otherName, roleId = victim }), HttpStatusCode.BadRequest)));
        Assert.Single((await JsonAsync(await reader.GetAsync(path))).GetProperty("people").EnumerateArray());
    }

    [Fact]
    public async Task TheOpenApiDocument_DescribesThePersonsRoutes()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        var persons = paths.GetProperty("/api/v1/incidents/{id}/persons");
        Assert.True(persons.TryGetProperty("get", out _));
        Assert.True(persons.TryGetProperty("post", out _));
        var entry = paths.GetProperty("/api/v1/incidents/{id}/persons/{involvementId}");
        Assert.True(entry.TryGetProperty("put", out _));
        Assert.True(entry.TryGetProperty("delete", out _));
        Assert.True(paths.GetProperty("/api/v1/incidents/{id}/persons/{involvementId}/refresh").TryGetProperty("post", out _));
    }

    private static JsonElement Person(JsonElement persons, Guid involvementId) =>
        Assert.Single(persons.GetProperty("people").EnumerateArray(), p => p.GetProperty("involvementId").GetGuid() == involvementId);
}

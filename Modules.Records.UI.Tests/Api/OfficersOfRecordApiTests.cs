using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Post-MVP item 1 through the HTTP API over the real host: an administrator sets a person's badge, a new report names its
/// writer the reporting officer with that badge, the screen's choices list the agency's people, and a save names and
/// replaces officers, with the rules' refusals as problem codes.
/// </summary>
public sealed class OfficersOfRecordApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static List<(string Role, Guid? UserId, string Name, string? Badge, string? Agency)> Officers(JsonElement incident) =>
        incident.GetProperty("officers").EnumerateArray().Select(o => (
            o.GetProperty("role").GetString()!,
            o.GetProperty("userId").ValueKind == JsonValueKind.Null ? (Guid?)null : o.GetProperty("userId").GetGuid(),
            o.GetProperty("name").GetString()!,
            o.GetProperty("badgeNumber").GetString(),
            o.GetProperty("otherAgency").GetString())).ToList();

    [Fact]
    public async Task Badges_are_set_by_an_administrator_and_officers_are_named_on_the_report()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency);
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var partner = await host.CreateUserAsync(RoleNames.Officer, agency);
        var outsider = await host.CreateUserAsync(RoleNames.Officer);
        using var admin = await host.SignedInAsync(adminAccount);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/personnel/{officer.UserId}/badge", new { badgeNumber = " b-12 " })).StatusCode);
        var taken = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/personnel/{partner.UserId}/badge", new { badgeNumber = "B-12" }), (HttpStatusCode)422);
        Assert.Equal("personnel.badge.taken", Problem.Code(taken));
        var self = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/personnel/{adminAccount.UserId}/badge", new { badgeNumber = "1" }), HttpStatusCode.Forbidden);
        Assert.Contains("Nobody sets their own", self.GetProperty("detail").GetString());
        var personnel = (await JsonAsync(await admin.GetAsync("/api/v1/personnel"))).EnumerateArray().ToDictionary(p => p.GetProperty("userId").GetGuid());
        Assert.Equal("B-12", personnel[officer.UserId].GetProperty("badgeNumber").GetString());

        using var client = await host.SignedInAsync(officer);
        var created = await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description = "Theft from a vehicle" }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var number = created.GetProperty("details").GetProperty("incidentNum").GetString();
        Assert.Equal([("Reporting", (Guid?)officer.UserId, officer.DisplayName, (string?)"B-12", (string?)null)], Officers(created));

        var choices = (await JsonAsync(await client.GetAsync("/api/v1/incidents/officer-choices"))).EnumerateArray().ToList();
        Assert.Contains(choices, c => c.GetProperty("userId").GetGuid() == partner.UserId && c.GetProperty("canReport").GetBoolean());
        Assert.DoesNotContain(choices, c => c.GetProperty("userId").GetGuid() == outsider.UserId);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = number,
            description = "Theft from a vehicle",
            officers = new object[]
            {
                new { role = "Reporting", userId = partner.UserId },
                new { role = "Assisting", userId = officer.UserId },
                new { role = "Assisting", name = "Tom Trooper", otherAgency = "Texas DPS", badgeNumber = "t-5" },
            },
        }));
        var read = await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"));
        Assert.Equal([
            ("Reporting", (Guid?)partner.UserId, partner.DisplayName, (string?)null, (string?)null),
            ("Assisting", officer.UserId, officer.DisplayName, "B-12", null),
            ("Assisting", null, "Tom Trooper", "T-5", "Texas DPS"),
        ], Officers(read));

        // A save without officers leaves them as they are; the rules' refusals carry their codes.
        await JsonAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum = number, description = "Theft from a vehicle, window broken" }));
        Assert.Equal(3, Officers(await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).Count);
        foreach (var (officers, code) in new (object[] Officers, string Code)[]
                 {
                     ([new { role = "Reporting", userId = partner.UserId }, new { role = "Reporting", userId = officer.UserId }], "officers.reporting.one"),
                     ([new { role = "Reporting", userId = outsider.UserId }], "officers.user.unknown"),
                     ([new { role = "Assisting", userId = officer.UserId }], "officers.reporting.required"),
                     ([new { role = "Reporting", userId = partner.UserId }, new { role = "Assisting", name = "Tom Trooper" }], "officers.other-agency"),
                 })
        {
            var refused = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum = number, description = "Theft", officers }), (HttpStatusCode)422);
            Assert.Equal(code, Problem.Code(refused));
        }
    }

    [Fact]
    public async Task An_arrest_names_its_arresting_transporting_and_assisting_officers_and_a_citation_its_issuing_officer()
    {
        // PR 2: the arrest's own choices and parts, over the same save; a citation's officer from the user creating it.
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency);
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var partner = await host.CreateUserAsync(RoleNames.Officer, agency);
        using (var admin = await host.SignedInAsync(adminAccount))
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/personnel/{officer.UserId}/badge", new { badgeNumber = "214" })).StatusCode);

        using var client = await host.SignedInAsync(officer);
        var nameId = await ApiRecords.CreatePersonAsync(client);
        var id = await ApiRecords.CreateArrestAsync(client, nameId);
        var created = await JsonAsync(await client.GetAsync($"/api/v1/arrests/{id}"));
        Assert.Equal([("Arresting", (Guid?)officer.UserId, officer.DisplayName, (string?)"214", (string?)null)], Officers(created));

        var choices = (await JsonAsync(await client.GetAsync("/api/v1/arrests/officer-choices"))).EnumerateArray().ToList();
        Assert.Contains(choices, c => c.GetProperty("userId").GetGuid() == partner.UserId && c.GetProperty("canReport").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        var save = new { nameId, arrestedAt = "2026-11-20T14:30:00" };
        await JsonAsync(await client.SaveAsync($"/api/v1/arrests/{id}", new
        {
            save.nameId,
            save.arrestedAt,
            officers = new object[]
            {
                new { role = "arresting", userId = partner.UserId },
                new { role = "Transporting", userId = officer.UserId },
                new { role = "Assisting", name = "Tom Trooper", otherAgency = "Texas DPS", badgeNumber = "t-5" },
            },
        }));
        Assert.Equal([
            ("Arresting", (Guid?)partner.UserId, partner.DisplayName, (string?)null, (string?)null),
            ("Transporting", officer.UserId, officer.DisplayName, "214", null),
            ("Assisting", null, "Tom Trooper", "T-5", "Texas DPS"),
        ], Officers(await JsonAsync(await client.GetAsync($"/api/v1/arrests/{id}"))));

        // A save without officers leaves them; the arrest's rules refuse with their codes.
        await JsonAsync(await client.SaveAsync($"/api/v1/arrests/{id}", save));
        Assert.Equal(3, Officers(await JsonAsync(await client.GetAsync($"/api/v1/arrests/{id}"))).Count);
        foreach (var (officers, code) in new (object[] Officers, string Code)[]
                 {
                     ([new { role = "Reporting", userId = partner.UserId }], "officers.role"),
                     ([new { role = "Transporting", userId = officer.UserId }], "officers.arresting.required"),
                     ([new { role = "Arresting", userId = partner.UserId }, new { role = "Transporting", userId = officer.UserId },
                       new { role = "Transporting", userId = partner.UserId }], "officers.transporting.one"),
                     ([new { role = "Arresting", userId = partner.UserId }, new { role = "Assisting", userId = partner.UserId }], "officers.repeated"),
                 })
        {
            var refused = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/arrests/{id}", new { save.nameId, save.arrestedAt, officers }), (HttpStatusCode)422);
            Assert.Equal(code, Problem.Code(refused));
        }

        var citation = await JsonAsync(await client.GetAsync($"/api/v1/citations/{await ApiRecords.CreateCitationAsync(client)}"));
        var profile = citation.GetProperty("officerProfile");
        Assert.Equal((officer.DisplayName, "214"), (profile.GetProperty("officerName").GetString(), profile.GetProperty("badgeOrIdentifier").GetString()));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheOfficerRoutes()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        Assert.True(paths.GetProperty("/api/v1/incidents/officer-choices").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/v1/arrests/officer-choices").TryGetProperty("get", out _));
        Assert.True(paths.GetProperty("/api/v1/personnel/{userId}/badge").TryGetProperty("put", out _));
    }
}

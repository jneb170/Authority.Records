using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An organization's type and closed date over the HTTP API (roadmap 1.13 PR 2): on create, through their own save
/// (<c>PUT /names/{id}/organization</c>) under the lock, the version and the antiforgery token, in the Names list's filters,
/// and the fixed list of types.
/// </summary>
public sealed class OrganizationNameApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_CreatesAnOrganizationWithAType_SavesItsClosedDate_AndFindsItByType()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Video");

        var created = await client.PostAsync("/api/v1/names", new { nameType = "Business", lastOrBusinessName = last, organizationType = "business", checkOrganizationFields = true });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var name = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("name");
        var id = name.GetProperty("id").GetGuid();
        Assert.Equal("Business", name.GetProperty("organizationType").GetString());

        var saved = await client.PutAsync($"/api/v1/names/{id}/organization",
            new { organizationType = "Business", closedOn = "2025-08-31", expectedVersion = name.GetProperty("version").GetGuid() });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var read = await saved.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(("Business", "2025-08-31"), (read.GetProperty("organizationType").GetString(), read.GetProperty("closedOn").GetString()));
        Assert.NotEqual(name.GetProperty("version").GetGuid(), read.GetProperty("version").GetGuid());

        // Sent again at the version it began with: refused, the newer save kept.
        var stale = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{id}/organization",
            new { organizationType = "HealthCare", expectedVersion = name.GetProperty("version").GetGuid() }), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));

        var page = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}&organizationType=Business"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(id, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var school = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}&organizationType=School"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(0, school.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task An_organization_with_no_type_carries_the_suggestion_and_is_listed_as_not_recorded()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = $"{Unique("Lone Star")} Credit Union";
        var id = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = last });

        var read = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("organizationType").ValueKind);
        Assert.Equal("FinancialInstitution", read.GetProperty("suggestedOrganizationType").GetString());

        var listed = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}&organizationTypeNotRecorded=true"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(id, Assert.Single(listed.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var typed = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}&organizationType=FinancialInstitution"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(0, typed.GetProperty("totalCount").GetInt32());

        var search = await client.PostAsync("/api/v1/names/search", new { nameContains = last, organizationTypeNotRecorded = true });
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var found = await search.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(id, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task An_unknown_type_or_a_type_on_a_person_is_a_field_error()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var unknown = await Problem.ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Business", lastOrBusinessName = Unique("Crew"), organizationType = "Gang" }), HttpStatusCode.BadRequest);
        var person = await Problem.ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = Unique("Reyes"), firstName = "Ana", organizationType = "Business" }), HttpStatusCode.BadRequest);
        var list = await Problem.ReadAsync(await client.GetAsync("/api/v1/names?organizationType=Gang"), HttpStatusCode.BadRequest);

        foreach (var problem in new[] { unknown, person, list })
        {
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty("OrganizationType", out _), problem.GetRawText());
        }

        var personId = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Okafor"), firstName = "Ada" });
        var onPerson = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{personId}/organization", new
        {
            organizationType = "Business",
            expectedVersion = (await (await client.GetAsync($"/api/v1/names/{personId}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetGuid(),
        }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name.organization.person-only", Problem.Code(onPerson));
    }

    [Fact]
    public async Task The_save_is_refused_while_another_user_holds_the_lock_and_without_the_antiforgery_token()
    {
        var holder = await host.CreateUserAsync(RoleNames.Officer);
        var other = await host.CreateUserAsync(RoleNames.Officer);
        using var holderClient = await host.SignedInAsync(holder);
        var id = await CreateNameAsync(holderClient, new { nameType = "Business", lastOrBusinessName = Unique("Walgreens"), organizationType = "Business" });
        var version = await VersionAsync(holderClient, id);
        Assert.Equal(HttpStatusCode.NoContent, (await holderClient.PostAsync($"/api/v1/names/{id}/lock")).StatusCode);
        using var client = await host.SignedInAsync(other);

        var locked = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{id}/organization",
            new { organizationType = "HealthCare", expectedVersion = version }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.ownership", Problem.Code(locked));

        var noToken = await holderClient.SendAsync(HttpMethod.Put, $"/api/v1/names/{id}/organization",
            new { organizationType = "HealthCare", expectedVersion = version }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(noToken, HttpStatusCode.BadRequest)));

        var unchanged = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Business", unchanged.GetProperty("organizationType").GetString());
    }

    [Fact]
    public async Task A_read_only_role_lists_the_types_but_cannot_save_one()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var analyst = await host.CreateUserAsync(RoleNames.Analyst);
        using var officerClient = await host.SignedInAsync(officer);
        var id = await CreateNameAsync(officerClient, new { nameType = "Business", lastOrBusinessName = Unique("Acme Pawn") });
        var version = await VersionAsync(officerClient, id);
        using var client = await host.SignedInAsync(analyst);

        var types = await (await client.GetAsync("/api/v1/names/organization-types")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Contains(types.EnumerateArray(), t => t.GetProperty("code").GetString() == "LawEnforcementAgency"
                                                     && t.GetProperty("label").GetString() == "Law enforcement agency");

        var refused = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{id}/organization",
            new { organizationType = "Business", expectedVersion = version }), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(refused));
    }

    [Fact]
    public async Task The_contact_roles_carry_their_labels_and_the_types_that_may_hold_each()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst));

        var roles = (await (await client.GetAsync("/api/v1/names/organization-contact-roles")).Content
            .ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray().ToList();

        Assert.Equal(
            ["Owner", "Officer", "Manager", "Employee", "KeyHolder", "EmergencyContact", "RegisteredAgent", "SecurityOrAlarm"],
            roles.Select(r => r.GetProperty("code").GetString()));
        var keyHolder = roles.Single(r => r.GetProperty("code").GetString() == "KeyHolder");
        Assert.Equal("Key holder", keyHolder.GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, keyHolder.GetProperty("organizationTypes").ValueKind);
        // D12: a church, a club, a school, an "other" or an unclassified organization holds building contacts only.
        var owner = roles.Single(r => r.GetProperty("code").GetString() == "Owner");
        Assert.Equal(
            ["Business", "FinancialInstitution", "Government", "LawEnforcementAgency", "HealthCare"],
            owner.GetProperty("organizationTypes").EnumerateArray().Select(t => t.GetString()));
    }

    [Fact]
    public async Task The_client_settings_say_what_a_new_organization_must_carry()
    {
        // Each agency its own, since the tests of a class share one database.
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        async Task<string?[]> RequiredAsync() =>
            (await (await client.GetAsync("/api/v1/agency/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json))
                .GetProperty("organizationRequiredFields").EnumerateArray().Select(c => c.GetString()).ToArray();

        // The type alone until the agency chooses (OrganizationRequiredFields.Default).
        Assert.Equal(["Type"], await RequiredAsync());

        // As the catalog resolves it: the codes in their own order, whatever the stored case and order.
        await host.SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.OrganizationRequiredFields, "phone, premises");
        Assert.Equal(["Premises", "Phone"], await RequiredAsync());

        await host.SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.OrganizationRequiredFields, "None");
        Assert.Empty(await RequiredAsync());
    }

    private static string Unique(string last) => $"{last}-{Guid.NewGuid():N}"[..(last.Length + 9)];

    private static async Task<Guid> VersionAsync(ApiClient client, Guid id) =>
        (await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetGuid();

    private static async Task<Guid> CreateNameAsync(ApiClient client, object body)
    {
        var response = await client.PostAsync("/api/v1/names", body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("name").GetProperty("id").GetGuid();
    }
}

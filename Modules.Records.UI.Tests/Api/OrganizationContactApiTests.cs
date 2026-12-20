using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An organization's contacts, its people and a location's organizations over the HTTP API (roadmap 1.13 PR 4): the
/// <c>contacts</c> detail routes under the organization's lock and the antiforgery token, the review route,
/// <c>GET /names/{id}/people</c> and <c>GET /locations/{id}/organizations</c>, their refusals, and a profile answer that never
/// lists the organization's own contacts (A3).
/// </summary>
public sealed class OrganizationContactApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_contact_is_added_corrected_reviewed_and_removed_and_only_the_people_view_lists_it()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var pharmacy = await CreateOrganizationAsync(officer, "Business");
        var person = await CreatePersonAsync(officer);
        var path = $"/api/v1/names/{pharmacy}/contacts";

        var added = await JsonAsync(await officer.PostAsync(path,
            new { contactNameId = person, role = "KeyHolder", fromDate = "2021-03-01", phone = "972-555-0191" }));
        var itemId = added.GetProperty("itemId").GetGuid();
        // The profile answered holds no contact of the organization, and does not name the contact at all.
        Assert.Equal(0, added.GetProperty("profile").GetProperty("organizations").GetArrayLength());
        Assert.DoesNotContain(person.ToString(), added.GetProperty("profile").GetRawText());
        // The same row again answers that row.
        Assert.Equal(itemId, (await JsonAsync(await officer.PostAsync(path,
            new { contactNameId = person, role = "KeyHolder", fromDate = "2021-03-01", phone = "972-555-0191" }))).GetProperty("itemId").GetGuid());

        var row = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/names/{pharmacy}/people"))).GetProperty("items").EnumerateArray());
        Assert.Equal((itemId, person, "KeyHolder", "Key holder", "972-555-0191", "2021-03-01"),
            (row.GetProperty("contactItemId").GetGuid(), row.GetProperty("nameId").GetGuid(), row.GetProperty("role").GetString(),
             row.GetProperty("roleLabel").GetString(), row.GetProperty("phone").GetString(), row.GetProperty("fromDate").GetString()![..10]));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("reviewedOn").ValueKind);

        await JsonAsync(await officer.PutAsync($"{path}/{itemId}", new { contactNameId = person, role = "EmergencyContact" }));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/{itemId}/review")).StatusCode);
        row = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/names/{pharmacy}/people"))).GetProperty("items").EnumerateArray());
        Assert.Equal(("EmergencyContact", JsonValueKind.Null, JsonValueKind.String),
            (row.GetProperty("role").GetString(), row.GetProperty("phone").ValueKind, row.GetProperty("reviewedOn").ValueKind));

        // The person's own profile lists their part.
        var part = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/names/{person}/profile"))).GetProperty("organizations").EnumerateArray());
        Assert.Equal((pharmacy, "EmergencyContact"), (part.GetProperty("organizationNameId").GetGuid(), part.GetProperty("role").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/{itemId}")).StatusCode);
        Assert.Equal(0, (await JsonAsync(await officer.GetAsync($"/api/v1/names/{pharmacy}/people"))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await officer.PostAsync($"{path}/{itemId}/review")).StatusCode);
    }

    [Fact]
    public async Task A_contact_the_organization_cannot_take_is_refused_with_its_code()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var church = await CreateOrganizationAsync(officer, "Religious");
        var store = await CreateOrganizationAsync(officer, "Business");
        var person = await CreatePersonAsync(officer);

        Assert.Equal("name.organization.contact-role", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{church}/contacts", new { contactNameId = person, role = "Manager" }),
            HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("name.profile.organization-only", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{person}/contacts", new { contactNameId = store, role = "KeyHolder" }),
            HttpStatusCode.UnprocessableEntity)));
        var unknownRole = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = person, role = "Member" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(unknownRole));
        Assert.True(unknownRole.GetProperty("errors").TryGetProperty("Role", out _), unknownRole.GetRawText());
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = Guid.NewGuid(), role = "KeyHolder" }),
            HttpStatusCode.UnprocessableEntity)));

        await JsonAsync(await officer.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = person, role = "KeyHolder", fromDate = "2021-03-01" }));
        Assert.Equal("name.profile.duplicate", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = person, role = "KeyHolder", fromDate = "2022-03-01" }),
            HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.NotFound, (await officer.PostAsync($"/api/v1/names/{Guid.NewGuid()}/contacts",
            new { contactNameId = person, role = "KeyHolder" })).StatusCode);
    }

    [Fact]
    public async Task The_contact_routes_keep_the_lock_the_permissions_and_the_antiforgery_token()
    {
        var agency = Guid.NewGuid();
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var store = await CreateOrganizationAsync(holder, "Business");
        var person = await CreatePersonAsync(holder);
        var itemId = (await JsonAsync(await holder.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = person, role = "Owner" })))
            .GetProperty("itemId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/names/{store}/lock")).StatusCode);

        Assert.StartsWith("record.lock", Problem.Code(await Problem.ReadAsync(
            await other.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = person, role = "Manager" }), HttpStatusCode.Conflict)));
        Assert.StartsWith("record.lock", Problem.Code(await Problem.ReadAsync(
            await other.PostAsync($"/api/v1/names/{store}/contacts/{itemId}/review"), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"/api/v1/names/{store}/lock")).StatusCode);

        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead, Permissions.NameRead, Permissions.LocationRead]);
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
        await JsonAsync(await reader.GetAsync($"/api/v1/names/{store}/people"));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = person, role = "Manager" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/v1/names/{store}/contacts/{itemId}/review")).StatusCode);

        holder.AntiforgeryToken = null;
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await holder.PostAsync($"/api/v1/names/{store}/contacts/{itemId}/review"), HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task The_people_and_the_location_lists_page_and_answer_404_for_a_record_not_there()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var location = await CreateLocationAsync(officer);
        var store = await CreateOrganizationAsync(officer, "Business", location);
        var keyHolder = await CreatePersonAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/names/{store}/contacts", new { contactNameId = keyHolder, role = "KeyHolder", phone = "972-555-0191" }));

        var here = await JsonAsync(await officer.GetAsync($"/api/v1/locations/{location}/organizations"));
        var organization = Assert.Single(here.GetProperty("items").EnumerateArray());
        Assert.Equal((store, 1), (organization.GetProperty("nameId").GetGuid(), here.GetProperty("totalCount").GetInt32()));
        var contact = Assert.Single(organization.GetProperty("contacts").EnumerateArray());
        Assert.Equal((keyHolder, "972-555-0191"), (contact.GetProperty("nameId").GetGuid(), contact.GetProperty("phone").GetString()));

        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/locations/{Guid.NewGuid()}/organizations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/names/{Guid.NewGuid()}/people")).StatusCode);
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await officer.GetAsync($"/api/v1/locations/{location}/organizations?pageSize=201"), HttpStatusCode.BadRequest)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await officer.GetAsync($"/api/v1/names/{store}/people?page=0"), HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task TheOpenApiDocument_DescribesTheContactRoutes()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
                 {
                     "/api/v1/names/{id}/contacts", "/api/v1/names/{id}/contacts/{itemId}", "/api/v1/names/{id}/contacts/{itemId}/review",
                     "/api/v1/names/{id}/people", "/api/v1/locations/{id}/organizations",
                 })
            Assert.True(paths.TryGetProperty(path, out _), path);
    }

    private static async Task<Guid> CreateOrganizationAsync(ApiClient client, string type, Guid? premises = null)
    {
        var created = await JsonAsync(await client.PostAsync("/api/v1/names", new
        {
            nameType = "Business",
            lastOrBusinessName = $"Org {Guid.NewGuid():N}"[..20],
            organizationType = type,
            premisesLocationId = premises,
        }), HttpStatusCode.Created);
        return created.GetProperty("name").GetProperty("id").GetGuid();
    }
}

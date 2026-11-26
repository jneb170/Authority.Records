using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The Master Location Index through the HTTP API (roadmap 1.25), end to end over the real host: create, lock, edit,
/// read back, release and list, and the refusals the Locations pages get from the same requests.
/// </summary>
public sealed class LocationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_CreatesLocksEditsReadsBackReleasesAndLists()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var street = Unique("Maple");

        var created = await client.PostAsync("/api/v1/locations", new { streetNumber = "4521", streetAddress = street, city = "Plano", zip = "75074" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = location.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/locations/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal(street, location.GetProperty("streetAddress").GetString());
        Assert.Equal(officer.UserId, location.GetProperty("createdBy").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/locations/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/locations/{id}/lock/renew")).StatusCode);

        var saved = await client.PutAsync($"/api/v1/locations/{id}", new
        {
            streetNumber = "4523",
            streetAddress = street,
            city = "Plano",
            zip = "75074",
            aptSuite = "Unit 2",
            commonPlaceName = "Maple Court",
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var readResponse = await client.GetAsync($"/api/v1/locations/{id}");
        Assert.True(readResponse.Headers.CacheControl?.NoStore, "Record responses must not be cached.");
        var read = await readResponse.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("4523", read.GetProperty("streetNumber").GetString());
        Assert.Equal("Unit 2", read.GetProperty("aptSuite").GetString());
        Assert.Equal("Maple Court", read.GetProperty("commonPlaceName").GetString());
        Assert.True(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(officer.UserId, read.GetProperty("modifiedBy").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/locations/{id}/lock")).StatusCode);
        var released = await (await client.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(released.GetProperty("isLocked").GetBoolean());

        // Listed and filtered by the query the Locations list uses.
        var page = await (await client.GetAsync($"/api/v1/locations?addressContains={Uri.EscapeDataString(street)}&zip=750"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(id, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var placed = await (await client.GetAsync($"/api/v1/locations?commonPlaceName=maple%20court&addressContains={Uri.EscapeDataString(street)}"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(1, placed.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task CreateAndSave_WithInvalidFields_Return400WithTheValidatorsFieldErrors()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var create = await Problem.ReadAsync(await client.PostAsync("/api/v1/locations", new { streetAddress = "", city = "Plano", zip = "75074-12345" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(create));
        Assert.Equal("Street address is required.", create.GetProperty("errors").GetProperty("StreetAddress")[0].GetString());
        Assert.True(create.GetProperty("errors").TryGetProperty("Zip", out _), create.GetRawText());

        // A save is held to the create's rules: it cannot blank the city or overflow a column.
        var id = await CreateLocationAsync(client, Unique("Elm"));
        var save = await Problem.ReadAsync(await client.PutAsync($"/api/v1/locations/{id}", new { streetAddress = "Elm", city = " ", address = new string('x', 501) }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(save));
        Assert.Equal("City is required.", save.GetProperty("errors").GetProperty("City")[0].GetString());
        Assert.True(save.GetProperty("errors").TryGetProperty("Address", out _), save.GetRawText());
        var unchanged = await (await client.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Plano", unchanged.GetProperty("city").GetString());
    }

    [Fact]
    public async Task Locations_AreSharedAcrossTheJurisdictionsAgencies_ButNotWithAnotherJurisdiction()
    {
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        var officerB = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB);
        var outsider = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        using var clientA = await host.SignedInAsync(officerA);
        var street = Unique("Cedar");
        var id = await CreateLocationAsync(clientA, street);

        using var clientB = await host.SignedInAsync(officerB);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync($"/api/v1/locations/{id}")).StatusCode);

        using var outside = await host.SignedInAsync(outsider);
        foreach (var response in new[]
                 {
                     await outside.GetAsync($"/api/v1/locations/{id}"),
                     await outside.PostAsync($"/api/v1/locations/{id}/lock"),
                     await outside.PutAsync($"/api/v1/locations/{id}", new { streetAddress = "Stolen", city = "Elsewhere" }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(street, problem.GetRawText());
        }

        var theirs = await (await outside.GetAsync($"/api/v1/locations?addressContains={Uri.EscapeDataString(street)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(0, theirs.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task WhileAnotherUserHoldsTheLock_SaveAndReleaseReturn409NamingTheHolder()
    {
        var holder = await host.CreateUserAsync(RoleNames.Officer);
        var other = await host.CreateUserAsync(RoleNames.Officer);
        using var holderClient = await host.SignedInAsync(holder);
        var street = Unique("Birch");
        var id = await CreateLocationAsync(holderClient, street);
        Assert.Equal(HttpStatusCode.NoContent, (await holderClient.PostAsync($"/api/v1/locations/{id}/lock")).StatusCode);
        using var client = await host.SignedInAsync(other);

        var save = await Problem.ReadAsync(await client.PutAsync($"/api/v1/locations/{id}", new { streetAddress = "Taken", city = "Plano" }), HttpStatusCode.Conflict);
        var release = await Problem.ReadAsync(await client.DeleteAsync($"/api/v1/locations/{id}/lock"), HttpStatusCode.Conflict);

        Assert.Equal("record.lock.ownership", Problem.Code(save));
        Assert.Equal("record.lock.release.denied", Problem.Code(release));
        foreach (var problem in new[] { save, release })
        {
            Assert.Equal(holder.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
            Assert.Contains("is editing this location", problem.GetProperty("detail").GetString());
        }

        var unchanged = await (await client.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(street, unchanged.GetProperty("streetAddress").GetString());
    }

    [Fact]
    public async Task ReadOnlyRole_MayListAndRead_ButNotCreate()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var analyst = await host.CreateUserAsync(RoleNames.Analyst);
        using var officerClient = await host.SignedInAsync(officer);
        var id = await CreateLocationAsync(officerClient, Unique("Oak"));
        using var client = await host.SignedInAsync(analyst);

        var create = await Problem.ReadAsync(await client.PostAsync("/api/v1/locations", new { streetAddress = "Nope", city = "Plano" }), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(create));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync($"/api/v1/locations/{id}", new { streetAddress = "Nope", city = "Plano" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/locations/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/locations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/locations")).StatusCode);
    }

    [Fact]
    public async Task RoleThatMayWriteButNotRead_StillGetsSuccessForItsWrites_NotA403()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.LocationRead).ToArray());
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);
        var street = Unique("Writeonly");

        var created = await client.PostAsync("/api/v1/locations", new { streetAddress = street, city = "Plano" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Null(created.Headers.Location);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(body.GetProperty("recordNumber").GetInt64() > 0);
        Assert.False(body.TryGetProperty("streetAddress", out _), body.GetRawText());

        // The id comes from someone who may read; the write-only role saves it and gets 204.
        var reader = await host.CreateUserAsync(RoleNames.Officer);
        using var readerClient = await host.SignedInAsync(reader);
        var page = await (await readerClient.GetAsync($"/api/v1/locations?addressContains={Uri.EscapeDataString(street)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/v1/locations/{id}", new { streetAddress = street, city = "Allen" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/locations/{id}")).StatusCode);
        var saved = await (await readerClient.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Allen", saved.GetProperty("city").GetString());
    }

    [Fact]
    public async Task DemoVisitor_CreateQuota_CountsLocations()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        using var client = await host.SignedInAsync(visitor);

        for (var i = 0; i < ApiTestHost.DemoCreatesPerWindow; i++)
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/locations", new { streetAddress = Unique("Quota"), city = "Plano" })).StatusCode);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/locations", new { streetAddress = Unique("Quota"), city = "Plano" }), HttpStatusCode.TooManyRequests);
        Assert.Equal("demo-limit", Problem.Code(problem));
    }

    private static string Unique(string street) => $"{street} {Guid.NewGuid():N}"[..(street.Length + 9)];

    private static async Task<Guid> CreateLocationAsync(ApiClient client, string street)
    {
        var response = await client.PostAsync("/api/v1/locations", new { streetAddress = street, city = "Plano" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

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

        var saved = await client.SaveAsync($"/api/v1/locations/{id}", new
        {
            kind = "Address",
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
        var save = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/locations/{id}", new { kind = "Address", streetAddress = "Elm", city = " ", address = new string('x', 501) }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(save));
        Assert.Equal("City is required.", save.GetProperty("errors").GetProperty("City")[0].GetString());
        Assert.True(save.GetProperty("errors").TryGetProperty("Address", out _), save.GetRawText());
        var unchanged = await (await client.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Plano", unchanged.GetProperty("city").GetString());
    }

    // ---- The kinds (roadmap 1.12, D9) ----

    [Fact]
    public async Task ABodyThatSaysItsKind_CreatesAndSavesTheWholeLocation()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var park = Unique("Haggard Park");

        var created = await client.PostAsync("/api/v1/locations", new
        {
            kind = "NamedPlace", city = "Plano", placeNames = new[] { park, "Old City Park" }, county = "Collin", premiseTypeCode = "18", floors = 0,
        });
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var location = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = location.GetProperty("id").GetGuid();
        Assert.Equal(("NamedPlace", "Unverified", park, park),
            (location.GetProperty("kind").GetString(), location.GetProperty("verificationStatus").GetString(),
             location.GetProperty("commonPlaceName").GetString(), location.GetProperty("streetLine").GetString()));
        Assert.Equal([park, "Old City Park"], location.GetProperty("placeNames").EnumerateArray().Select(n => n.GetString()));
        // Its streets are told apart from its name, which can be a person's: it has none.
        Assert.Equal("", location.GetProperty("streets").GetString());
        Assert.Equal(("Collin", "18", 0),
            (location.GetProperty("county").GetString(), location.GetProperty("premiseTypeCode").GetString(), location.GetProperty("floors").GetInt32()));

        // What the body leaves out is cleared.
        var saved = await client.SaveAsync($"/api/v1/locations/{id}", new { kind = "Intersection", streetAddress = "15th", crossStreetName = "K", city = "Plano" });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var corner = await saved.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(("Intersection", "15th & K", "K"),
            (corner.GetProperty("kind").GetString(), corner.GetProperty("streetLine").GetString(), corner.GetProperty("crossStreetName").GetString()));
        Assert.Equal("15th & K", corner.GetProperty("streets").GetString());
        Assert.Empty(corner.GetProperty("placeNames").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, corner.GetProperty("county").ValueKind);

        // A named place with a street leads with its name; the street alone stands beside it.
        var residence = Unique("Diaz residence");
        var house = await client.PostAsync("/api/v1/locations", new
        {
            kind = "NamedPlace", streetNumber = "4512", streetAddress = "Harborview", city = "Plano", placeNames = new[] { residence },
        });
        Assert.True(house.StatusCode == HttpStatusCode.Created, await house.Content.ReadAsStringAsync());
        var home = await house.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(($"{residence}, 4512 Harborview", "4512 Harborview"), (home.GetProperty("streetLine").GetString(), home.GetProperty("streets").GetString()));
    }

    /// <summary>
    /// A save replaces every field, so one that does not say the kind comes from a client that does not know what it would clear, such as a page
    /// of an older version still open in a tab. It is refused, and the location stays as it was.
    /// </summary>
    [Fact]
    public async Task ASaveWithoutAKind_IsRefused_AndClearsNothing()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var street = Unique("Maple");
        var created = await client.PostAsync("/api/v1/locations", new
        {
            kind = "Address", streetNumber = "4521", streetAddress = street, city = "Plano", county = "Collin", unitType = "STE", aptSuite = "400",
        });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();

        foreach (var body in new object[]
                 {
                     new { streetNumber = "4523", streetAddress = street, city = "Plano", aptSuite = "400" },
                     new { streetAddress = street, city = "Plano", county = "Denton" },
                     new { kind = " ", streetAddress = street, city = "Plano" },
                 })
        {
            var refused = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/locations/{id}", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(refused));
            Assert.Equal(["Kind"], refused.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        }

        var read = await (await client.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(("4521", "Collin", "STE", "400"),
            (read.GetProperty("streetNumber").GetString(), read.GetProperty("county").GetString(), read.GetProperty("unitType").GetString(), read.GetProperty("aptSuite").GetString()));
    }

    // ---- The duplicate check (roadmap 1.12 PR 4, D12) ----

    [Fact]
    public async Task ALocationThatIsThere_IsAMatch_AndStopsACreateOrASaveThatAsks_UntilItIsConfirmedAsAnotherPlace()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var street = Unique("Maple");
        var there = await CreateLocationAsync(client, street);

        var found = await client.PostAsync("/api/v1/locations/matches", new { streetAddress = street.ToUpperInvariant(), city = "plano" });
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var match = Assert.Single((await found.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray());
        Assert.Equal(there, match.GetProperty("locationId").GetGuid());
        Assert.Equal((street, "Plano", "Address", false, false),
            (match.GetProperty("streetLine").GetString(), match.GetProperty("city").GetString(), match.GetProperty("kind").GetString(),
             match.GetProperty("isDeleted").GetBoolean(), match.GetProperty("hasConflicts").GetBoolean()));
        Assert.Equal("SAME_ADDRESS", Assert.Single(match.GetProperty("evidence").EnumerateArray()).GetProperty("code").GetString());
        var nothing = await Problem.ReadAsync(await client.PostAsync("/api/v1/locations/matches", new { city = "Plano" }), HttpStatusCode.BadRequest);
        Assert.True(nothing.GetProperty("errors").TryGetProperty("StreetAddress", out _), nothing.GetRawText());

        async Task RefusedAsync(HttpResponseMessage response)
        {
            var refused = await Problem.ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("location.possible-duplicate", Problem.Code(refused));
            Assert.Equal(there, Assert.Single(refused.GetProperty("matches").EnumerateArray()).GetProperty("locationId").GetGuid());
            Assert.DoesNotContain(street, refused.GetProperty("detail").GetString());
        }

        await RefusedAsync(await client.PostAsync("/api/v1/locations", new { streetAddress = street, city = "Plano", checkMatches = true }));
        // The ids answer a question that was asked.
        var unasked = await Problem.ReadAsync(await client.PostAsync("/api/v1/locations",
            new { streetAddress = street, city = "Plano", confirmedDifferentFrom = new[] { there } }), HttpStatusCode.BadRequest);
        Assert.True(unasked.GetProperty("errors").TryGetProperty("ConfirmedDifferentFrom", out _), unasked.GetRawText());

        var created = await client.PostAsync("/api/v1/locations", new { streetAddress = $"{street} Ext", city = "Plano", checkMatches = true });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
        await RefusedAsync(await client.SaveAsync($"/api/v1/locations/{id}", new { kind = "Address", streetAddress = street, city = "Plano", checkMatches = true }));
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync($"/api/v1/locations/{id}",
            new { kind = "Address", streetAddress = street, city = "Plano", checkMatches = true, confirmedDifferentFrom = new[] { there } })).StatusCode);
    }

    // ---- The point (roadmap 1.12 PR 3, D4, D10) ----

    [Fact]
    public async Task ThePoint_IsSentAndReadAsNumbers()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var street = Unique("Maple");
        var created = await client.PostAsync("/api/v1/locations", new
        {
            kind = "Address", streetAddress = street, city = "Plano", latitude = 33.0198, longitude = -96.69890049, coordinateSource = "Geocoder", geocodeQuality = "Rooftop",
        });
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var location = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = location.GetProperty("id").GetGuid();
        Assert.Equal((33.0198, -96.6989, "Geocoder"), Point(location));
        Assert.Equal(("Rooftop", false), (location.GetProperty("geocodeQuality").GetString(), location.GetProperty("coordinatesUnreadable").GetBoolean()));

        async Task<JsonElement> SavedAsync(object body)
        {
            var response = await client.SaveAsync($"/api/v1/locations/{id}", body);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        }

        // A point that moved says so, and where it came from is unknown unless it is said.
        Assert.Equal((32.7767, -96.797, "Unspecified"), Point(await SavedAsync(new { kind = "Address", streetAddress = street, city = "Plano", latitude = 32.7767, longitude = -96.797 })));

        foreach (var (body, field) in new (object, string)[]
                 {
                     (new { kind = "Address", streetAddress = street, city = "Plano", latitude = 33.0198 }, "Longitude"),
                     (new { kind = "Address", streetAddress = street, city = "Plano", latitude = 95, longitude = 10 }, "Latitude"),
                 })
        {
            var problem = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/locations/{id}", body), HttpStatusCode.BadRequest);
            Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        }

        var cleared = await SavedAsync(new { kind = "Address", streetAddress = street, city = "Plano" });
        foreach (var name in new[] { "latitude", "longitude", "coordinateSource", "legacyCoordinatesText" })
            Assert.Equal(JsonValueKind.Null, cleared.GetProperty(name).ValueKind);

        static (double, double, string?) Point(JsonElement l) =>
            (l.GetProperty("latitude").GetDouble(), l.GetProperty("longitude").GetDouble(), l.GetProperty("coordinateSource").GetString());
    }

    /// <summary>
    /// Roadmap 1.12 PR 10: the coordinate text that nobody could read comes with the location and with its row in the review queue, no body writes
    /// it, and a save takes it away only when it says so.
    /// </summary>
    [Fact]
    public async Task CoordinateTextNobodyCouldRead_IsReadOnly_UntilASaveDismissesIt()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var street = Unique("Gate");
        var id = await CreateLocationAsync(client, street);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Locations.IgnoreQueryFilters().Where(l => l.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.LegacyCoordinatesText, "past the 2nd gate").SetProperty(l => l.CoordinatesUnreadable, true));
            await db.LocationReadModels.IgnoreQueryFilters().Where(l => l.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.LegacyCoordinatesText, "past the 2nd gate").SetProperty(l => l.CoordinatesUnreadable, true));
        }

        async Task<(string?, bool)> TextAsync() =>
            Text(await (await client.GetAsync($"/api/v1/locations/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json));
        async Task<(string?, bool)> SavedAsync(object body)
        {
            var response = await client.SaveAsync($"/api/v1/locations/{id}", body);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return Text(await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json));
        }

        Assert.Equal(("past the 2nd gate", true), await TextAsync());
        var queued = (await (await client.PostAsync("/api/v1/locations/review-queue", new { reasons = new[] { "CoordinatesUnreadable" }, pageSize = 100 }))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("location"));
        Assert.Equal(("past the 2nd gate", true), Text(Assert.Single(queued, l => l.GetProperty("id").GetGuid() == id)));

        Assert.Equal(("past the 2nd gate", true),
            await SavedAsync(new { kind = "Address", streetAddress = street, city = "Plano", comments = "Dog", legacyCoordinatesText = "33.02, -96.699" }));
        Assert.Equal((null, false), await SavedAsync(new { kind = "Address", streetAddress = street, city = "Plano", comments = "Dog", dismissUnreadCoordinates = true }));
        Assert.Equal((null, false), await TextAsync());

        static (string?, bool) Text(JsonElement l) => (l.GetProperty("legacyCoordinatesText").GetString(), l.GetProperty("coordinatesUnreadable").GetBoolean());
    }

    [Fact]
    public async Task AKindThatLacksWhatItNeeds_Returns400NamingTheField()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var id = await CreateLocationAsync(client, Unique("Elm"));
        foreach (var (body, field) in new (object, string)[]
                 {
                     (new { kind = "Intersection", streetAddress = "15th", city = "Plano" }, "CrossStreetName"),
                     (new { kind = "NamedPlace", city = "Plano" }, "PlaceNames"),
                     (new { kind = "DescribedPlace", city = "Plano" }, "PlaceDescription"),
                     (new { kind = "CoordinatesOnly", latitude = 95, longitude = 10 }, "Latitude"),
                     (new { kind = "Corner", streetAddress = "15th", city = "Plano" }, "Kind"),
                 })
        {
            foreach (var response in new[] { await client.PostAsync("/api/v1/locations", body), await client.SaveAsync($"/api/v1/locations/{id}", body) })
            {
                var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
                Assert.Equal("validation", Problem.Code(problem));
                Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(e => e.Name));
            }
        }
    }

    /// <summary>
    /// Roadmap 1.12 PR 4 (D13): the filters that hold a typed address, a name or a point are taken in the search's body, and the GET
    /// takes none of them, so that they never travel in a URL.
    /// </summary>
    [Fact]
    public async Task TheSearchInABody_TakesTheNewFilters_AndTheGetDoesNot()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        }
        async Task<Guid> CreateAsync(object body) =>
            (await JsonAsync(await client.PostAsync("/api/v1/locations", body), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        async Task<List<Guid>> FoundAsync(object body) =>
            (await JsonAsync(await client.PostAsync("/api/v1/locations/search", body))).GetProperty("items").EnumerateArray().Select(l => l.GetProperty("id").GetGuid()).ToList();

        // Nor in a log or an exception message.
        Assert.Equal("LocationSearchRequest", new Modules.Records.UI.Api.LocationSearchRequest(PlaceName: "The Mill", NearLatitude: 35.12).ToString());

        var low = await CreateAsync(new { kind = "Address", streetNumber = "1210", streetAddress = "Quorndon Street", city = "Plano", latitude = 35.12, longitude = -101.45, placeNames = new[] { "The Mill", "Quill Works" } });
        var high = await CreateAsync(new { kind = "Address", streetNumber = "1290", streetAddress = "Quorndon St", city = "Plano", latitude = 35.121, longitude = -101.45 });
        var corner = await CreateAsync(new { kind = "Intersection", streetAddress = "Quorndon St", crossStreetName = "Vexley Avenue", city = "Plano" });

        Assert.Equal([low], await FoundAsync(new { addressContains = "quorndon st", streetNumberFrom = 1200, streetNumberTo = 1250 }));
        Assert.Equal([corner], await FoundAsync(new { crossStreetContains = "vexley ave" }));
        Assert.Equal([corner], await FoundAsync(new { addressContains = "Vexley Ave & Quorndon St" }));
        Assert.Equal([corner], await FoundAsync(new { kind = "Intersection", addressContains = "quorndon" }));
        Assert.Equal([low], await FoundAsync(new { placeName = "quill works" }));
        // By an area of a layer the agency does not have, nothing: the filter reached the list.
        Assert.Empty(await FoundAsync(new { addressContains = "quorndon", areaLayerId = Guid.NewGuid(), areaCode = "11" }));
        // Nearest first when there is a point, and as asked when the request says how.
        Assert.Equal([high, low], await FoundAsync(new { nearLatitude = 35.121, nearLongitude = -101.45, radiusMeters = 200 }));
        Assert.Equal([low, high], await FoundAsync(new { nearLatitude = 35.121, nearLongitude = -101.45, radiusMeters = 200, descending = true }));
        Assert.Equal([low, high], await FoundAsync(new { nearLatitude = 35.121, nearLongitude = -101.45, radiusMeters = 200, sort = "num", descending = false }));
        Assert.Equal([high], await FoundAsync(new { nearLatitude = 35.121, nearLongitude = -101.45, radiusMeters = 200, pageSize = 1 }));

        // In the export too, which takes the search's body.
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var csv = await (await records.PostAsync("/api/v1/locations/export", new { addressContains = "quorndon", streetNumberFrom = 1251 })).Content.ReadAsStringAsync();
        Assert.Contains("1290", csv);
        Assert.DoesNotContain("1210", csv);

        // The GET leaves out what it does not know, as any unknown name in a query string.
        var get = await JsonAsync(await client.GetAsync("/api/v1/locations?addressContains=quorndon&placeName=quill&crossStreet=vexley&streetNumberFrom=9999&kind=NamedPlace&nearLatitude=1"));
        Assert.Equal(3, get.GetProperty("totalCount").GetInt32());

        foreach (var (body, field) in new (object, string)[]
                 {
                     (new { kind = "Corner" }, "kind"),
                     (new { streetNumberFrom = 5, streetNumberTo = 4 }, "streetNumberTo"),
                     (new { nearLatitude = 35.12, radiusMeters = 100 }, "nearLongitude"),
                     (new { nearLatitude = 35.12, nearLongitude = -101.45, radiusMeters = 9_000 }, "radiusMeters"),
                     (new { sort = "distance" }, "sortField"),
                     (new { areaLayerId = Guid.NewGuid() }, "areaCode"),
                     (new { areaCode = "11" }, "areaLayerId"),
                 })
        {
            var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/locations/search", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), e => string.Equals(e.Name, field, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task HazardNotes_AreWrittenReviewedAndRemoved_WithoutTheLocationsLock()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        await host.AddPicklistItemAsync(agency, PicklistTypes.PremiseHazard, "Dog", "Dog");
        var created = await officer.PostAsync("/api/v1/locations", new { streetNumber = "12", streetAddress = Unique("Birch"), city = "Plano" });
        var place = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
        var path = $"/api/v1/locations/{place}/premise-notes";
        async Task<JsonElement> ReadAsync(ApiClient client, string query = "") =>
            await (await client.GetAsync(path + query)).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);

        // Another user is editing the location: a note is the agency's own record and does not wait for them.
        using var editor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PostAsync($"/api/v1/locations/{place}/lock")).StatusCode);

        var written = await officer.PostAsync(path, new { categoryCode = "Dog", sourceType = "Officer", remarks = "Large dog" });
        Assert.Equal(HttpStatusCode.Created, written.StatusCode);
        var id = (await written.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
        var note = Assert.Single((await ReadAsync(analyst)).GetProperty("notes").EnumerateArray());
        Assert.Equal((id, "Dog", "Large dog", "Current"), (note.GetProperty("id").GetGuid(), note.GetProperty("category").GetString(),
            note.GetProperty("remarks").GetString(), note.GetProperty("state").GetString()));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", note.GetProperty("reviewOn").GetString());

        var version = note.GetProperty("version").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync($"{path}/{id}", new { categoryCode = "Dog", remarks = "Two dogs", expectedVersion = version })).StatusCode);
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{path}/{id}", new { categoryCode = "Dog", remarks = "Three dogs", expectedVersion = version }), HttpStatusCode.Conflict)));
        var noVersion = await Problem.ReadAsync(await officer.PutAsync($"{path}/{id}", new { categoryCode = "Dog" }), HttpStatusCode.BadRequest);
        Assert.True(noVersion.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
        Assert.Equal("premise-note.category", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync(path, new { categoryCode = "Lion", sourceType = "Officer" }), HttpStatusCode.UnprocessableEntity)));
        // A report that is not there is about the body.
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(await officer.PostAsync(path, new
        {
            categoryCode = "Dog", sourceType = "Report", sourceOwnerType = "Incident", sourceOwnerId = Guid.NewGuid(),
        }), HttpStatusCode.UnprocessableEntity)));

        // Whoever reads locations reads the notes and changes none.
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.PostAsync(path, new { categoryCode = "Dog", sourceType = "Officer" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.SendAsync(HttpMethod.Delete, $"{path}/{id}", new { reason = "Gone", expectedVersion = version })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.GetAsync($"{path}?includePast=true")).StatusCode);

        // To another agency of the jurisdiction the place is there and the note is not; to another jurisdiction neither is.
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        Assert.Empty((await ReadAsync(otherAgency)).GetProperty("notes").EnumerateArray());
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        foreach (var refused in new[]
        {
            await otherAgency.PutAsync($"{path}/{id}", new { categoryCode = "Dog", remarks = "No dog", expectedVersion = version }),
            await otherAgency.SendAsync(HttpMethod.Delete, $"{path}/{id}", new { reason = "Not ours", expectedVersion = version }),
            await outsider.GetAsync(path),
            await outsider.PostAsync(path, new { categoryCode = "Dog", sourceType = "Officer" }),
            await outsider.SendAsync(HttpMethod.Delete, $"{path}/{id}", new { reason = "Not ours", expectedVersion = version }),
        })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.NotFound)));

        var noReason = await Problem.ReadAsync(await officer.SendAsync(HttpMethod.Delete, $"{path}/{id}", new { }), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("Reason", out _) && noReason.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
        // The version before the change says something else than what is there now.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await officer.SendAsync(HttpMethod.Delete, $"{path}/{id}", new { reason = "They moved out", expectedVersion = version }), HttpStatusCode.Conflict)));
        version = Assert.Single((await ReadAsync(officer)).GetProperty("notes").EnumerateArray()).GetProperty("version").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await officer.SendAsync(HttpMethod.Delete, $"{path}/{id}", new { reason = "They moved out", expectedVersion = version })).StatusCode);
        Assert.Empty((await ReadAsync(officer)).GetProperty("notes").EnumerateArray());
        var removed = Assert.Single((await ReadAsync(officer, "?includePast=true")).GetProperty("notes").EnumerateArray());
        Assert.Equal(("Removed", "They moved out"), (removed.GetProperty("state").GetString(), removed.GetProperty("removedReason").GetString()));

        // A note and a place that are not there.
        foreach (var gone in new[]
        {
            await officer.SendAsync(HttpMethod.Delete, $"{path}/{Guid.NewGuid()}", new { reason = "Gone", expectedVersion = version }),
            await officer.GetAsync($"/api/v1/locations/{Guid.NewGuid()}/premise-notes"),
            await officer.PostAsync($"/api/v1/locations/{Guid.NewGuid()}/premise-notes", new { categoryCode = "Dog", sourceType = "Officer" }),
        })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(gone, HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task ALocationToReview_IsListedWithItsReasons_AndVerifiedUnderTheLockWithTheVersionShown()
    {
        var agency = Guid.NewGuid();
        var editing = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var editor = await host.SignedInAsync(editing);
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        var street = $"{Unique("Elm")} & K Ave";
        var place = await CreateLocationAsync(officer, street);
        const string queue = "/api/v1/locations/review-queue";
        var verify = $"/api/v1/locations/{place}/verify";
        async Task<JsonElement?> InQueueAsync(object? body) =>
            (await (await officer.PostAsync(queue, body)).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("items").EnumerateArray()
                .Where(i => i.GetProperty("location").GetProperty("id").GetGuid() == place).Select(i => (JsonElement?)i).SingleOrDefault();

        var row = (await InQueueAsync(new { reasons = new[] { "PossibleIntersection" }, pageSize = 100 }))!.Value;
        Assert.Equal(["PossibleIntersection"], row.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(("Unverified", street), (row.GetProperty("location").GetProperty("verificationStatus").GetString(), row.GetProperty("location").GetProperty("streetAddress").GetString()));
        Assert.Null(await InQueueAsync(new { reasons = new[] { "NoteDue" }, pageSize = 100 }));
        // Newest first, and with no body too.
        Assert.NotNull(await InQueueAsync(new { }));
        Assert.Equal(HttpStatusCode.OK, (await officer.PostAsync(queue)).StatusCode);
        var expectedVersion = row.GetProperty("location").GetProperty("version").GetGuid();

        // What is asked for wrongly, by who may not, or about a place that is not there.
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PostAsync(queue, new { reasons = new[] { "Haunted" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PostAsync(queue, new { pageSize = 201 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.PostAsync(queue, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.PostAsync(verify, new { expectedVersion })).StatusCode);
        var noVersion = await Problem.ReadAsync(await officer.PostAsync(verify, new { }), HttpStatusCode.BadRequest);
        Assert.True(noVersion.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/locations/{Guid.NewGuid()}/verify", new { expectedVersion }), HttpStatusCode.NotFound)));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.PostAsync(verify, new { expectedVersion }), HttpStatusCode.NotFound)));
        Assert.Equal(0, (await (await outsider.PostAsync(queue, new { })).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("totalCount").GetInt32());

        // While somebody edits it, it is not verified.
        Assert.Equal(HttpStatusCode.NoContent, (await editor.PostAsync($"/api/v1/locations/{place}/lock")).StatusCode);
        var held = await Problem.ReadAsync(await officer.PostAsync(verify, new { expectedVersion }), HttpStatusCode.Conflict);
        Assert.Equal(("record.lock.ownership", editing.UserId), (Problem.Code(held), held.GetProperty("lockedBy").GetProperty("userId").GetGuid()));
        Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync($"/api/v1/locations/{place}/lock")).StatusCode);
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync(verify, new { expectedVersion = Guid.NewGuid() }), HttpStatusCode.Conflict)));

        var verified = await officer.PostAsync(verify, new { expectedVersion });
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        var location = await verified.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Verified", location.GetProperty("verificationStatus").GetString());
        Assert.EndsWith("Z", location.GetProperty("verifiedAtUtc").GetString());
        Assert.NotEqual(expectedVersion, location.GetProperty("version").GetGuid());
        // When is told; who is the audit log's to say.
        Assert.False(location.TryGetProperty("verifiedByUserId", out _));
        Assert.Null(await InQueueAsync(new { pageSize = 100 }));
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
                     await outside.SaveAsync($"/api/v1/locations/{id}", new { kind = "Address", streetAddress = "Stolen", city = "Elsewhere" }),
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

        var save = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/locations/{id}", new { kind = "Address", streetAddress = "Taken", city = "Plano" }), HttpStatusCode.Conflict);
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
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SaveAsync($"/api/v1/locations/{id}", new { streetAddress = "Nope", city = "Plano" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/locations/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/locations/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/locations")).StatusCode);
    }

    [Fact]
    public async Task RoleThatHoldsWriteWithoutRead_HoldsNeither_AndItsWritesAre403()
    {
        // D34 (roadmap 1.3 PR 6): location.write is held only with location.read.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.LocationRead).ToArray());
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsync("/api/v1/locations", new { streetAddress = Unique("Writeonly"), city = "Plano" })).StatusCode);
    }

    [Fact]
    public async Task DemoVisitor_CreateQuota_CountsLocations()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, demoVisitor: true);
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

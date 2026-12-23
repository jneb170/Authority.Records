using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The picklists a region publishes (<c>/api/v1/region/picklists</c>, roadmap 3.11 PR 12, D31), over the real host: a
/// jurisdiction admin publishes, locks and withdraws a list, each agency has it in its own, and an agency's own Admin is
/// refused all of it and told of the lock. What a copy does to each item is <c>RegionPicklistPlanTests</c>' to show.
/// </summary>
public sealed class RegionPicklistApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/region/picklists";
    private const string Jails = $"{Route}/{PicklistTypes.BookingFacility}";
    private const string OwnLists = "/api/v1/admin/picklists";

    private sealed record Region(Guid Jurisdiction, Guid AgencyA, Guid AgencyB, TestAccount Admin);

    private async Task<Region> NewRegionAsync()
    {
        var region = new Region(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null!);
        await host.EnsureAgencyAsync(region.AgencyA, region.Jurisdiction, "Alder Police", "ALD");
        await host.EnsureAgencyAsync(region.AgencyB, region.Jurisdiction, "Birch Police", "BIR");
        return region with { Admin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty, jurisdictionId: region.Jurisdiction) };
    }

    private static object Item(string value, string label, bool isActive = true) => new { value, label, isActive };
    private static object Body(int? edition, bool? locked, params object[] items) => new { items, locked, edition };

    private static string? Text(JsonElement e, string property) => e.GetProperty(property).GetString();
    private static IEnumerable<string?> Names(JsonElement e, string property) => e.GetProperty(property).EnumerateArray().Select(n => n.GetString());

    private static async Task<List<JsonElement>> ItemsAsync(ApiClient agency) =>
        [.. (await JsonAsync(await agency.GetAsync($"{OwnLists}/{PicklistTypes.BookingFacility}/items"))).EnumerateArray()];

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Supervisor)]
    public async Task An_agencys_own_people_are_refused_whatever_their_role(string role)
    {
        var region = await NewRegionAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, region.AgencyA, jurisdictionId: region.Jurisdiction));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Jails)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync(Jails, Body(0, false, Item("County", "County jail")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Jails}/preview", Body(null, false, Item("County", "County jail")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{Jails}?edition=0")).StatusCode);
        Assert.Empty(await ItemsAsync(client));
    }

    [Fact]
    public async Task A_jurisdiction_admin_publishes_locks_and_withdraws_a_list_every_agency_of_the_region_has()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);
        using var agency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, region.AgencyB, jurisdictionId: region.Jurisdiction));
        using var elsewhere = await host.SignedInAsync((await NewRegionAsync()).Admin);

        var list = await JsonAsync(await admin.GetAsync(Jails));
        Assert.Equal((0, false, "Booking Facility"), (list.GetProperty("edition").GetInt32(), list.GetProperty("published").GetBoolean(), Text(list, "name")));

        var preview = (await JsonAsync(await admin.PostAsync($"{Jails}/preview", Body(null, true, Item("County", "County jail"))))).EnumerateArray().ToList();
        Assert.Equal(["Alder Police", "Birch Police"], preview.Select(a => Text(a, "name")));
        Assert.All(preview, a => Assert.Equal(["County jail"], Names(a.GetProperty("effect"), "added")));
        Assert.Empty(await ItemsAsync(agency));

        var published = await JsonAsync(await admin.PutAsync(Jails, Body(0, true, Item("County", "County jail"))));
        Assert.Equal(1, published.GetProperty("edition").GetInt32());
        Assert.Equal(["Alder Police", "Birch Police"], Names(published, "copiedTo"));
        Assert.Empty(Names(published, "notCopiedTo"));

        // The agency has it as its own, is told whose it is, and may not change it: a refusal of a rule, not a record's lock.
        var item = Assert.Single(await ItemsAsync(agency));
        Assert.Equal(("County", "County jail"), (Text(item, "value"), Text(item, "label")));
        var given = await JsonAsync(await agency.GetAsync($"{OwnLists}/{PicklistTypes.BookingFacility}/region"));
        Assert.True(given.GetProperty("published").GetBoolean() && given.GetProperty("locked").GetBoolean());
        Assert.Equal(item.GetProperty("id").GetGuid(), Assert.Single(given.GetProperty("items").EnumerateArray()).GetProperty("itemId").GetGuid());
        var row = (await JsonAsync(await agency.GetAsync(OwnLists))).EnumerateArray().Single(l => Text(l, "type") == PicklistTypes.BookingFacility);
        Assert.True(row.GetProperty("fromRegion").GetBoolean() && row.GetProperty("regionLocked").GetBoolean());
        foreach (var refused in new[]
                 {
                     await agency.PostAsync($"{OwnLists}/{PicklistTypes.BookingFacility}/items", new { value = "Own", label = "Own", sortOrder = 1 }),
                     await agency.PutAsync($"/api/v1/admin/picklist-items/{item.GetProperty("id").GetGuid()}", new { label = "Own", sortOrder = 1 }),
                 })
            Assert.Equal("picklist.region-locked", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.UnprocessableEntity)));

        // Another region has none of it.
        Assert.False((await JsonAsync(await elsewhere.GetAsync(Jails))).GetProperty("published").GetBoolean());

        var withdrawn = await JsonAsync(await admin.DeleteAsync($"{Jails}?edition=1"));
        Assert.Empty(Names(withdrawn, "notCopiedTo"));
        Assert.Equal(HttpStatusCode.Created, (await agency.PostAsync(
            $"{OwnLists}/{PicklistTypes.BookingFacility}/items", new { value = "Own", label = "Own", sortOrder = 1 })).StatusCode);
        Assert.Equal(2, (await ItemsAsync(agency)).Count);
        Assert.Equal(2, (await host.AuditRowsOfAsync(region.Admin.UserId)).Count(r => r.EventType == "RegionPicklistPublished"));
    }

    [Fact]
    public async Task What_the_rules_refuse_says_so_under_its_field_or_by_its_code()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);
        await JsonAsync(await admin.PutAsync(Jails, Body(0, false, Item("County", "County jail"), Item("City", "City holding"))));

        await Problem.ReadAsync(await admin.GetAsync($"{Route}/NoSuchList"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await admin.GetAsync($"{Route}/{PicklistTypes.VehicleMake}"), HttpStatusCode.NotFound); // an official code table

        async Task InvalidAsync(string field, HttpResponseMessage response) =>
            Assert.True((await Problem.ReadAsync(response, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty(field, out _), field);
        await InvalidAsync("PicklistType", await admin.PutAsync($"{Route}/{PicklistTypes.VehicleMake}", Body(0, false, Item("FORD", "Ford"))));
        await InvalidAsync("Items", await admin.PutAsync(Jails, Body(1, false)));
        await InvalidAsync("Items", await admin.PutAsync(Jails, new { locked = false, edition = 1 }));
        await InvalidAsync("Locked", await admin.PutAsync(Jails, Body(1, null, Item("County", "County jail"))));
        await InvalidAsync("Edition", await admin.PutAsync(Jails, Body(null, false, Item("County", "County jail"))));
        await InvalidAsync("Edition", await admin.DeleteAsync(Jails));

        // Published items stay in the list, and an old copy of it is never saved over a newer one.
        Assert.Equal("region-picklist.item-left-out", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync(Jails, Body(1, false, Item("County", "County jail"))), HttpStatusCode.UnprocessableEntity)));
        await Problem.ReadAsync(await admin.PutAsync(Jails, Body(0, false, Item("County", "A"), Item("City", "B"))), HttpStatusCode.Conflict);
        await Problem.ReadAsync(await admin.DeleteAsync($"{Jails}?edition=0"), HttpStatusCode.Conflict);
        Assert.Equal(1, (await JsonAsync(await admin.GetAsync(Jails))).GetProperty("edition").GetInt32());
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused()
    {
        var region = await NewRegionAsync();
        using var admin = await host.SignedInAsync(region.Admin);

        foreach (var (method, route) in new[] { (HttpMethod.Put, Jails), (HttpMethod.Delete, $"{Jails}?edition=0"), (HttpMethod.Post, $"{Jails}/preview") })
        {
            var response = await admin.SendAsync(method, route, method == HttpMethod.Delete ? null : Body(0, false, Item("County", "County jail")), withToken: false);
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        }
    }
}

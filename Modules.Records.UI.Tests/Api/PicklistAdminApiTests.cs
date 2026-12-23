using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The agency's picklists through the HTTP API (roadmap 1.25 PR 14, slice G), over the real host: the admin list with
/// inactive items, adding, relabelling, switching off and on, the required setting and the NCIC table, and the refusals
/// (another agency's item in the same jurisdiction, an unknown list, a duplicate code, widths, the permission, the token).
/// </summary>
public sealed class PicklistAdminApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Lists = "/api/v1/admin/picklists";
    private const string Items = "/api/v1/admin/picklist-items";

    private static async Task<JsonElement?> ItemAsync(ApiClient client, string type, Guid id) =>
        (await JsonAsync(await client.GetAsync($"{Lists}/{type}/items"))).EnumerateArray()
            .Cast<JsonElement?>().SingleOrDefault(i => i!.Value.GetProperty("id").GetGuid() == id);

    [Fact]
    public async Task TheTypes_AreListed_WithTheirNamesGroupsAndNcicTables_InGroupOrder()
    {
        // Classic retirement B5: the Picklists screen's list, every type once, the NCIC table where one can be loaded.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));

        var lists = (await JsonAsync(await supervisor.GetAsync(Lists))).EnumerateArray().ToList();

        Assert.Equal(PicklistTypes.All.Order(StringComparer.Ordinal), lists.Select(l => l.GetProperty("type").GetString()).Order(StringComparer.Ordinal));
        var eyeColor = Assert.Single(lists, l => l.GetProperty("type").GetString() == PicklistTypes.EyeColor);
        Assert.Equal(("Eye Color", "mni", "Master Name Index", "MNI"), (eyeColor.GetProperty("displayName").GetString(),
            eyeColor.GetProperty("groupKey").GetString(), eyeColor.GetProperty("groupName").GetString(), eyeColor.GetProperty("groupTag").GetString()));
        var ncic = eyeColor.GetProperty("ncicTable");
        Assert.Equal("EYE", ncic.GetProperty("field").GetString());
        Assert.True(ncic.GetProperty("codeCount").GetInt32() > 5, ncic.GetRawText());
        Assert.Equal(JsonValueKind.Null, Assert.Single(lists, l => l.GetProperty("type").GetString() == PicklistTypes.Court)
            .GetProperty("ncicTable").ValueKind);
        // The workflow lists first, then the name index: the groups in their order, each group's lists by name.
        var groups = lists.Select(l => l.GetProperty("groupKey").GetString()).Distinct().ToList();
        Assert.Equal(["records", "mni"], groups.Take(2));
        Assert.All(lists.GroupBy(l => l.GetProperty("groupKey").GetString()), g =>
        {
            var names = g.Select(l => l.GetProperty("displayName").GetString()!).ToList();
            Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
        });

        using var anonymous = host.NewClient();
        await Problem.ReadAsync(await anonymous.GetAsync(Lists), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnItemThatCannotBeSwitchedOff_SaysSo()
    {
        // Classic retirement B5: the screen offers no Switch off for a NIBRS type of loss, so the list says which items those are.
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        var roles = (await JsonAsync(await admin.GetAsync($"{Lists}/{PicklistTypes.PropertyInvolvementRole}/items"))).EnumerateArray().ToList();

        Assert.NotEmpty(roles);
        Assert.All(roles, r => Assert.Equal(PropertyInvolvementRoles.OfficialLossTypes.Contains(r.GetProperty("value").GetString()!),
            r.GetProperty("cannotBeSwitchedOff").GetBoolean()));
        Assert.Contains(roles, r => r.GetProperty("cannotBeSwitchedOff").GetBoolean());
        Assert.Contains(roles, r => !r.GetProperty("cannotBeSwitchedOff").GetBoolean());
    }

    [Fact]
    public async Task AnItem_IsAdded_Relabelled_SwitchedOffAndOn_AndAudited()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);
        const string type = PicklistTypes.Court;

        var id = (await JsonAsync(await admin.PostAsync($"{Lists}/{type}/items", new { value = "MUNI2", label = "Municipal court 2", sortOrder = 40 }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var item = (await ItemAsync(admin, type, id))!.Value;
        Assert.Equal("MUNI2", item.GetProperty("value").GetString());
        Assert.False(item.GetProperty("isSystemDefault").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"{Items}/{id}", new { label = "Municipal court, north", sortOrder = 41 })).StatusCode);
        item = (await ItemAsync(admin, type, id))!.Value;
        Assert.Equal("Municipal court, north", item.GetProperty("label").GetString());
        Assert.Equal(41, item.GetProperty("sortOrder").GetInt32());

        // Off: still in the admin list, gone from the picker's.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Items}/{id}/deactivate")).StatusCode);
        Assert.False((await ItemAsync(admin, type, id))!.Value.GetProperty("isActive").GetBoolean());
        Assert.DoesNotContain((await JsonAsync(await admin.GetAsync($"/api/v1/picklists/{type}"))).EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Items}/{id}/activate")).StatusCode);
        Assert.Contains((await JsonAsync(await admin.GetAsync($"/api/v1/picklists/{type}"))).EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == id);

        // The required setting, read back through the lookup.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{Lists}/{type}/setting", new { isRequired = true })).StatusCode);
        Assert.True((await JsonAsync(await admin.GetAsync($"/api/v1/picklists/{type}/setting"))).GetProperty("isRequired").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{Lists}/{type}/setting", new { isRequired = false })).StatusCode);
        Assert.False((await JsonAsync(await admin.GetAsync($"/api/v1/picklists/{type}/setting"))).GetProperty("isRequired").GetBoolean());

        // Each change is in the trail from the API: its change rows, which stand for the request's own row (D5).
        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.AggregateId == id && r.Category == "Change").ToList();
        Assert.True(rows.Count >= 4, string.Join(", ", rows.Select(r => r.ActionType)));
        Assert.All(rows, r => Assert.Equal(AuditSources.Api, r.Source));
    }

    [Fact]
    public async Task AnItemAddedToAListNobodyHasRead_JoinsItsDefaults()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        await JsonAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.ArrestType}/items", new { value = "WRIT", label = "Writ", sortOrder = 90 }),
            HttpStatusCode.Created);

        var items = (await JsonAsync(await admin.GetAsync($"/api/v1/picklists/{PicklistTypes.ArrestType}"))).EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("value").GetString() == "WRIT");
        Assert.Contains(items, i => i.GetProperty("isSystemDefault").GetBoolean());
        // A default's code is taken too.
        var aDefault = items.First(i => i.GetProperty("isSystemDefault").GetBoolean()).GetProperty("value").GetString();
        await Problem.ReadAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.ArrestType}/items", new { value = aDefault, label = "Again", sortOrder = 91 }),
            (HttpStatusCode)422);
    }

    [Fact]
    public async Task TheDefaultsAnAgencyLacks_AreNamed_AndAdded_WithNothingItHasChanged()
    {
        // Arrest to court, after PR 4: an agency from before the arrest types said how an arrest came about.
        const string type = PicklistTypes.ArrestType;
        var agency = Guid.NewGuid();
        await host.AddPicklistItemAsync(agency, type, "Custodial", "Custodial");
        var off = await host.AddPicklistItemAsync(agency, type, "Warrant", "Our warrant", active: false);
        var ownCase = await host.AddPicklistItemAsync(agency, type, "ONVIEW", "On-view arrest");
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);
        string[] missing = ["WarrantOtherAgency", "TurnedSelfIn", "Summons", "OtherAgency"];

        Assert.Equal(missing, await MissingAsync(admin));
        var added = await JsonAsync(await admin.PostAsync($"{Lists}/{type}/missing-defaults"));
        Assert.Equal(missing, Values(added.GetProperty("added")));

        var items = (await JsonAsync(await admin.GetAsync($"{Lists}/{type}/items"))).EnumerateArray().ToList();
        Assert.Equal(7, items.Count);
        Assert.Equal(missing, items.Skip(3).Select(i => i.GetProperty("value").GetString()));
        Assert.All(items.Skip(3), i => Assert.True(i.GetProperty("isActive").GetBoolean() && i.GetProperty("isSystemDefault").GetBoolean()));
        Assert.False((await ItemAsync(admin, type, off))!.Value.GetProperty("isActive").GetBoolean());
        Assert.Equal("On-view arrest", (await ItemAsync(admin, type, ownCase))!.Value.GetProperty("label").GetString());
        // Each item added is in the agency's trail.
        Assert.Equal(4, (await host.AuditRowsForAsync(account.UserId)).Count(r => r.RecordType == "Picklist" && r.Category == "Change"));

        // Nothing is left to add, and asking again adds nothing.
        Assert.Empty(await MissingAsync(admin));
        Assert.Empty(Values((await JsonAsync(await admin.PostAsync($"{Lists}/{type}/missing-defaults"))).GetProperty("added")));
        Assert.Equal(7, (await JsonAsync(await admin.GetAsync($"{Lists}/{type}/items"))).GetArrayLength());

        // Another list is refused, and so is an officer.
        var other = await Problem.ReadAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/missing-defaults"), HttpStatusCode.BadRequest);
        Assert.True(other.GetProperty("errors").TryGetProperty("PicklistType", out _), other.GetRawText());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await Problem.ReadAsync(await officer.PostAsync($"{Lists}/{type}/missing-defaults"), HttpStatusCode.Forbidden);

        static IReadOnlyList<string?> Values(JsonElement items) => [.. items.EnumerateArray().Select(i => i.GetProperty("value").GetString())];
        static async Task<IReadOnlyList<string?>> MissingAsync(ApiClient client) =>
            Values((await JsonAsync(await client.GetAsync(Lists))).EnumerateArray()
                .Single(l => l.GetProperty("type").GetString() == PicklistTypes.ArrestType).GetProperty("missingDefaults"));
    }

    [Fact]
    public async Task AnAgencyThatHasNotReadAList_LacksNoDefault_AsTheFirstReadGivesItAll()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        var arrestTypes = (await JsonAsync(await admin.GetAsync(Lists))).EnumerateArray()
            .Single(l => l.GetProperty("type").GetString() == PicklistTypes.ArrestType);

        Assert.Equal(0, arrestTypes.GetProperty("missingDefaults").GetArrayLength());
        Assert.Equal(6, (await JsonAsync(await admin.GetAsync($"{Lists}/{PicklistTypes.ArrestType}/items"))).GetArrayLength());
    }

    [Fact]
    public async Task AnotherAgencysItem_InTheSameJurisdiction_IsNotFound_AndLeftAsItWas()
    {
        // Agencies A and B share the test jurisdiction, and picklist items are kept per agency.
        var other = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.Court, $"A{Guid.NewGuid():N}"[..20], "Agency A's court");
        var account = await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB);
        using var admin = await host.SignedInAsync(account);

        var refused = await Problem.ReadAsync(await admin.PutAsync($"{Items}/{other}", new { label = "Taken over", sortOrder = 1 }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(refused));
        await Problem.ReadAsync(await admin.PostAsync($"{Items}/{other}/deactivate"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await admin.PostAsync($"{Items}/{other}/activate"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await admin.PostAsync($"{Items}/{Guid.NewGuid()}/deactivate"), HttpStatusCode.NotFound);
        // The refusal names the item tried, as the record type its change rows carry, so an auditor sees which item was probed
        // beside what was done to it.
        var probe = Assert.Single(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == "UpdatePicklistItemCommand" && r.Outcome == AuditOutcomes.NotFound);
        Assert.Equal(other, probe.AggregateId);
        Assert.Equal("Picklist", probe.RecordType);

        using var adminA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyA));
        var item = (await ItemAsync(adminA, PicklistTypes.Court, other))!.Value;
        Assert.Equal("Agency A's court", item.GetProperty("label").GetString());
        Assert.True(item.GetProperty("isActive").GetBoolean());
        Assert.Null(await ItemAsync(admin, PicklistTypes.Court, other));
    }

    [Fact]
    public async Task Refusals_AreTheRequestsOwn()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        foreach (var type in new[] { "FavouriteColour", PicklistTypes.Retired.InvestigativeUnit })
        {
            var unknown = await Problem.ReadAsync(
                await admin.PostAsync($"{Lists}/{type}/items", new { value = "X", label = "X", sortOrder = 1 }), HttpStatusCode.BadRequest);
            Assert.True(unknown.GetProperty("errors").TryGetProperty("PicklistType", out _), unknown.GetRawText());
            var setting = await Problem.ReadAsync(await admin.PutAsync($"{Lists}/{type}/setting", new { isRequired = true }), HttpStatusCode.BadRequest);
            Assert.True(setting.GetProperty("errors").TryGetProperty("PicklistType", out _), setting.GetRawText());
        }

        var wide = await Problem.ReadAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/items",
            new { value = new string('V', 101), label = new string('L', 201), sortOrder = 1 }), HttpStatusCode.BadRequest);
        Assert.True(wide.GetProperty("errors").TryGetProperty("Value", out _), wide.GetRawText());
        Assert.True(wide.GetProperty("errors").TryGetProperty("Label", out _), wide.GetRawText());
        var blank = await Problem.ReadAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/items",
            new { value = "", label = "", sortOrder = 1 }), HttpStatusCode.BadRequest);
        Assert.True(blank.GetProperty("errors").TryGetProperty("Value", out _), blank.GetRawText());
        Assert.True(blank.GetProperty("errors").TryGetProperty("Label", out _), blank.GetRawText());
        var spaced = await Problem.ReadAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/items",
            new { value = " X", label = "Spaced", sortOrder = 1 }), HttpStatusCode.BadRequest);
        Assert.True(spaced.GetProperty("errors").TryGetProperty("Value", out _), spaced.GetRawText());

        var id = (await JsonAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/items", new { value = "DUP", label = "First", sortOrder = 1 }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        // Switched off, its code is still taken.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Items}/{id}/deactivate")).StatusCode);
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/items", new { value = "DUP", label = "Second", sortOrder = 2 }), (HttpStatusCode)422)));

        var relabel = await Problem.ReadAsync(await admin.PutAsync($"{Items}/{id}", new { label = new string('L', 201), sortOrder = 1 }), HttpStatusCode.BadRequest);
        Assert.True(relabel.GetProperty("errors").TryGetProperty("Label", out _), relabel.GetRawText());

        // The setting's flag is required: left out it would make the list optional.
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{Lists}/{PicklistTypes.Court}/setting", new { }), HttpStatusCode.BadRequest)));
    }

    [Theory]
    [InlineData(PicklistTypes.Retired.OrganizationType)]
    [InlineData(PicklistTypes.Retired.OrganizationInvolvementRole)]
    public async Task A_retired_organization_list_is_refused_everything_but_switching_an_item_off(string type)
    {
        // Roadmap 1.13 (D4, A2): the items stay, switched off; nothing through the API adds, changes, seeds or switches one on.
        var agency = Guid.NewGuid();
        var on = await host.AddPicklistItemAsync(agency, type, "Gang", "Gang");
        var off = await host.AddPicklistItemAsync(agency, type, "Other", "Other", active: false);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));

        foreach (var refused in new[]
                 {
                     await admin.PostAsync($"{Lists}/{type}/items", new { value = "Club", label = "Club", sortOrder = 9 }),
                     await admin.PutAsync($"{Items}/{on}", new { label = "Street crew", sortOrder = 1 }),
                     await admin.PostAsync($"{Items}/{off}/activate"),
                     await admin.PutAsync($"{Lists}/{type}/setting", new { isRequired = true }),
                 })
            Assert.Equal("picklist.retired", Problem.Code(await Problem.ReadAsync(refused, (HttpStatusCode)422)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Items}/{on}/deactivate")).StatusCode);
        // Not on the Picklists page's list of types.
        Assert.DoesNotContain((await JsonAsync(await admin.GetAsync(Lists))).EnumerateArray(),
            t => t.GetProperty("type").GetString() == type);
    }

    [Fact]
    public async Task TheNcicTable_IsLoaded_OnlyWithTheCodeTablePermission()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));

        var loaded = await JsonAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.VehicleStyle}/ncic-import"));
        Assert.True(loaded.GetProperty("added").GetInt32() > 0, loaded.GetRawText());
        var again = await JsonAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.VehicleStyle}/ncic-import"));
        Assert.Equal(0, again.GetProperty("added").GetInt32());

        var noTable = await Problem.ReadAsync(await admin.PostAsync($"{Lists}/{PicklistTypes.Court}/ncic-import"), HttpStatusCode.BadRequest);
        Assert.True(noTable.GetProperty("errors").TryGetProperty("PicklistType", out _), noTable.GetRawText());

        // A supervisor keeps the picklists but not the official code tables.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        await Problem.ReadAsync(await supervisor.PostAsync($"{Lists}/{PicklistTypes.VehicleStyle}/ncic-import"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AnOfficer_IsForbidden_AndAChange_NeedsTheToken_AndASignIn()
    {
        var id = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.Court, $"O{Guid.NewGuid():N}"[..20], "Officer's court");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyId: ApiTestHost.AgencyA));

        await Problem.ReadAsync(await officer.PostAsync($"{Lists}/{PicklistTypes.Court}/items", new { value = "OFF", label = "Off", sortOrder = 1 }),
            HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Items}/{id}", new { label = "Mine", sortOrder = 1 }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync($"{Items}/{id}/deactivate"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Lists}/{PicklistTypes.Court}/setting", new { isRequired = true }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync($"{Lists}/{PicklistTypes.VehicleStyle}/ncic-import"), HttpStatusCode.Forbidden);

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyA));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Post, $"{Items}/{id}/deactivate", null, withToken: false), HttpStatusCode.BadRequest)));
        Assert.True((await ItemAsync(admin, PicklistTypes.Court, id))!.Value.GetProperty("isActive").GetBoolean());

        using var anonymous = host.NewClient();
        await Problem.ReadAsync(await anonymous.GetAsync($"{Lists}/{PicklistTypes.Court}/items"), HttpStatusCode.Unauthorized);
    }
}

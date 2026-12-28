using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The role order and what an agency gives each role (<c>/api/v1/roles/order</c>, <c>/api/v1/roles/settings</c>, roadmap 3.11 PR 10,
/// D20 to D22) over the real host: set by whoever manages the agency's roles, used by the people of the role, and nobody's access.
/// The tests share one database, so each keeps to roles of its own and takes away what it set.
/// </summary>
public sealed class RoleSettingsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Screen = ConfigurationKeys.StartingScreen;

    private static string Route(string role) => $"/api/v1/roles/{role}/settings/{Screen}";

    private static async Task DoneAsync(Task<HttpResponseMessage> request) => Assert.Equal(HttpStatusCode.NoContent, (await request).StatusCode);

    private static async Task<(string? Value, string? Source, string? LockedBy)> MineAsync(ApiClient client)
    {
        var mine = (await JsonAsync(await client.GetAsync("/api/v1/me/settings"))).GetProperty("settings").EnumerateArray()
            .Single(s => s.GetProperty("key").GetString() == Screen);
        return (mine.GetProperty("value").GetString(), mine.GetProperty("source").GetString(), mine.GetProperty("lockedBy").GetString());
    }

    private static async Task<List<string?>> OrderAsync(ApiClient client) =>
        [.. (await JsonAsync(await client.GetAsync("/api/v1/roles/settings"))).GetProperty("order").EnumerateArray().Select(r => r.GetProperty("role").GetString())];

    [Fact]
    public async Task An_administrator_gives_a_role_a_starting_screen_and_its_people_have_it()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        await DoneAsync(admin.PutAsync(Route(RoleNames.Records), new { value = "Search", locked = false }));
        Assert.Equal(("Search", "Role", null), await MineAsync(clerk));
        Assert.Equal(("Home", "Default", null), await MineAsync(officer));

        await JsonAsync(await clerk.PutAsync("/api/v1/me/settings", new { settings = new[] { new { key = Screen, value = "FirstList" } } }));
        Assert.Equal(("FirstList", "User", null), await MineAsync(clerk));
        await DoneAsync(admin.PutAsync(Route(RoleNames.Records), new { value = "Search", locked = true }));
        Assert.Equal(("Search", "Role", "Role"), await MineAsync(clerk));

        var seen = (await JsonAsync(await admin.GetAsync("/api/v1/roles/settings"))).GetProperty("settings").EnumerateArray()
            .Single(s => s.GetProperty("key").GetString() == Screen);
        var records = seen.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("role").GetString() == RoleNames.Records);
        Assert.Equal((Screen, "Search", true, "Role", true),
            (seen.GetProperty("key").GetString(), records.GetProperty("ownValue").GetString(), records.GetProperty("locked").GetBoolean(),
                records.GetProperty("source").GetString(), records.GetProperty("canOpen").GetBoolean()));

        await DoneAsync(admin.DeleteAsync(Route(RoleNames.Records)));
        Assert.Equal(("FirstList", "User", null), await MineAsync(clerk));
    }

    [Fact]
    public async Task The_order_is_set_and_reset_and_changes_nobodys_permissions()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        async Task<string> HeldAsync() => (await JsonAsync(await officer.GetAsync("/api/v1/auth/me"))).GetProperty("permissions").GetRawText();
        var before = await HeldAsync();
        Assert.Equal(RoleNames.Agency, await OrderAsync(admin));

        await DoneAsync(admin.PutAsync("/api/v1/roles/order", new { roles = new[] { RoleNames.Officer, RoleNames.Admin } }));
        Assert.Equal([RoleNames.Officer, RoleNames.Admin], (await OrderAsync(admin)).Take(2));
        Assert.Equal(before, await HeldAsync());

        await DoneAsync(admin.DeleteAsync("/api/v1/roles/order"));
        Assert.Equal(RoleNames.Agency, await OrderAsync(admin));
    }

    [Fact]
    public async Task A_request_that_cannot_work_is_refused_where_it_is_wrong()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        async Task<List<string>> ErrorsAsync(Task<HttpResponseMessage> request) =>
            [.. (await Problem.ReadAsync(await request, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name)];

        Assert.Equal(["Value"], await ErrorsAsync(admin.PutAsync(Route(RoleNames.Officer), new { value = "Dashboard", locked = false })));
        Assert.Equal(["Value"], await ErrorsAsync(admin.PutAsync(Route(RoleNames.Officer), new { locked = false })));
        // Left out, a lock would be lifted by somebody who did not mean to.
        Assert.Equal(["Locked"], await ErrorsAsync(admin.PutAsync(Route(RoleNames.Officer), new { value = "Search" })));
        Assert.Equal(["Key"], await ErrorsAsync(admin.PutAsync($"/api/v1/roles/{RoleNames.Officer}/settings/Theme", new { value = "dark", locked = false })));
        Assert.Equal(["Roles"], await ErrorsAsync(admin.PutAsync("/api/v1/roles/order", new { })));
        Assert.Equal(["Roles"], await ErrorsAsync(admin.PutAsync("/api/v1/roles/order", new { roles = new[] { "custom-abcdef123456" } })));
        await Problem.ReadAsync(await admin.PutAsync(Route("custom-abcdef123456"), new { value = "Search", locked = false }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await admin.DeleteAsync(Route("NoSuchRole")), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Only_whoever_manages_the_roles_reads_or_changes_them()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var anonymous = host.NewClient();

        foreach (var (client, status) in new[] { (supervisor, HttpStatusCode.Forbidden), (anonymous, HttpStatusCode.Unauthorized) })
        {
            Assert.Equal(status, (await client.GetAsync("/api/v1/roles/settings")).StatusCode);
            Assert.Equal(status, (await client.PutAsync("/api/v1/roles/order", new { roles = new[] { RoleNames.Admin } })).StatusCode);
            Assert.Equal(status, (await client.DeleteAsync("/api/v1/roles/order")).StatusCode);
            Assert.Equal(status, (await client.PutAsync(Route(RoleNames.Officer), new { value = "Search", locked = true })).StatusCode);
            Assert.Equal(status, (await client.DeleteAsync(Route(RoleNames.Officer))).StatusCode);
        }
    }

    /// <summary>The agency's settings route takes the lock (D20) for a setting somebody below may hold, and leaves it where the request does not say.</summary>
    [Fact]
    public async Task The_agency_locks_a_setting_through_its_settings_route()
    {
        var settings = $"/api/v1/configuration/settings/{Screen}";
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher));

        Assert.True((await admin.PutAsync(settings, new { value = "Search", locked = true })).IsSuccessStatusCode);
        Assert.Equal(("Search", "Agency", "Agency"), await MineAsync(dispatcher));
        Assert.True((await admin.PutAsync(settings, new { value = "FirstList" })).IsSuccessStatusCode);
        Assert.Equal(("FirstList", "Agency", "Agency"), await MineAsync(dispatcher));
        var refused = await Problem.ReadAsync(await admin.PutAsync(Route(RoleNames.Dispatcher), new { value = "Home", locked = false }), HttpStatusCode.BadRequest);
        Assert.Equal("Your agency has set \"Starting screen\" to First list they can read and locked it, so a role can't have its own.",
            refused.GetProperty("errors").GetProperty("Value")[0].GetString());

        Assert.True((await admin.DeleteAsync(settings)).IsSuccessStatusCode);
        Assert.Equal(("Home", "Default", null), await MineAsync(dispatcher));
        var rule = await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.ReleaseResponseDays}", new { value = "5", locked = true });
        Assert.Equal(HttpStatusCode.BadRequest, rule.StatusCode);
    }
}

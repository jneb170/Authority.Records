using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The roadmap's "Done when" for the role editor and the agency's units (1.3R, R28), against the real host: an administrator makes a
/// "Reserve officer" role from Patrol officer without approval rights and gives it from today, and limits a module (records release,
/// as internal affairs is not built) to a unit they make. Both take effect in what the menu is made of (<c>GET /auth/me</c>), the
/// lists and the API, for people who stay signed in and with no restart.
/// </summary>
public sealed class RoleEditorDoneWhenTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_reserve_officer_made_from_patrol_officer_does_that_work_and_no_approvals_or_cases()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var today = await host.AgencyTodayAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var officers = await ReportAsync(officer);

        // Copied without what the agency does not trust a reserve officer with, nor the lookups, which Admin does not hold to give.
        var patrol = await RoleAsync(admin, RoleNames.Officer);
        var kept = Grants(patrol).Where(g => !g.Permission.EndsWith(".approve", StringComparison.Ordinal) && !g.Permission.StartsWith("case.", StringComparison.Ordinal)
            && !g.Permission.StartsWith("lookup.", StringComparison.Ordinal)).ToList();
        Assert.True(kept.Count < Grants(patrol).Count);
        var key = (await JsonOfAsync(await admin.PostAsync("/api/v1/roles", new
        {
            name = "Reserve officer", copyFrom = RoleNames.Officer, grants = kept.Select(g => new { permission = g.Permission, scope = g.Scope }),
        }), HttpStatusCode.Created)).GetProperty("role").GetString()!;

        // Given from today to somebody who holds nothing else.
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        await TakeStandingRolesAsync(account);
        await JsonOfAsync(await admin.PostAsync($"/api/v1/personnel/{account.UserId}/roles", new { role = key, startsOn = today }), HttpStatusCode.Created);
        using var reserve = await host.SignedInAsync(account);

        var me = await MeAsync(reserve);
        Assert.Equal(["Reserve officer"], Strings(me, "roleNames"));
        Assert.Equal(kept.Select(g => g.Permission).Order(), Strings(me, "permissions").Order());

        // Reads the agency's reports, writes their own and nobody else's.
        Assert.Contains((await JsonOfAsync(await reserve.GetAsync("/api/v1/incidents"))).GetProperty("page").GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == officers);
        var own = await ReportAsync(reserve);
        Assert.Equal(HttpStatusCode.OK, (await reserve.GetAsync($"/api/v1/incidents/{own}")).StatusCode);
        await ForbiddenAsync(await reserve.PostAsync($"/api/v1/incidents/{own}/review/approve", new { expectedVersion = 1 }));
        await ForbiddenAsync(await reserve.GetAsync("/api/v1/cases"));

        // What the agency changes in the role counts at the next request of the same session.
        var role = await RoleAsync(admin, key);
        await JsonOfAsync(await admin.PutAsync($"/api/v1/roles/{key}/grants", new
        {
            grants = Grants(role).Append((Permission: Permissions.CaseRead, Scope: "agency")).Select(g => new { permission = g.Permission, scope = g.Scope }),
            expectedVersion = role.GetProperty("version").GetInt64(),
        }));
        Assert.Contains(Permissions.CaseRead, Strings(await MeAsync(reserve), "permissions"));
        Assert.Equal(HttpStatusCode.OK, (await reserve.GetAsync("/api/v1/cases")).StatusCode);
        await ForbiddenAsync(await reserve.PostAsync($"/api/v1/incidents/{own}/review/approve", new { expectedVersion = 1 }));
    }

    [Fact]
    public async Task Records_release_limited_to_a_unit_is_there_for_its_members_and_gone_for_everybody_else()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var memberAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var member = await host.SignedInAsync(memberAccount);
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        foreach (var clerk in new[] { member, outsider })
            Assert.True(await HasReleaseAsync(clerk));

        // Both stay signed in from here on.
        var unit = (await JsonOfAsync(await admin.PostAsync("/api/v1/units", new { name = "Open records", kind = 0 }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await JsonOfAsync(await admin.PostAsync($"/api/v1/personnel/{memberAccount.UserId}/assignments",
            new { unitId = unit, position = 0, kind = 0, startsOn = await host.AgencyTodayAsync(agency), confirmRestrictedAccess = true }), HttpStatusCode.Created);
        var limited = await JsonOfAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Release}/units",
            new { limited = true, unitIds = new[] { unit }, expectedVersion = 0 }));

        Assert.True(await HasReleaseAsync(member));
        Assert.False(await HasReleaseAsync(outsider));
        // The rest of the clerk's work is as it was.
        Assert.Equal(HttpStatusCode.OK, (await outsider.GetAsync("/api/v1/incidents")).StatusCode);

        // Lifted, it is everybody's again.
        await JsonOfAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Release}/units",
            new { limited = false, unitIds = Array.Empty<Guid>(), expectedVersion = limited.GetProperty("version").GetInt64(), confirmRestrictedAccess = true }));
        Assert.True(await HasReleaseAsync(outsider));
    }

    // ---- Set-up ----

    /// <summary>Whether records release is in the person's menu (its read permission, in <c>/auth/me</c>), which its list agrees with.</summary>
    private static async Task<bool> HasReleaseAsync(ApiClient client)
    {
        var inMenu = Strings(await MeAsync(client), "permissions").Contains(Permissions.ReleaseRead);
        var list = await client.GetAsync("/api/v1/release-requests");
        if (inMenu)
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        else
            await ForbiddenAsync(list);
        return inMenu;
    }

    private static async Task<Guid> ReportAsync(ApiClient by) =>
        (await JsonOfAsync(await by.PostAsync("/api/v1/incidents", new { description = "Theft from a vehicle" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<JsonElement> RoleAsync(ApiClient admin, string role) =>
        (await JsonOfAsync(await admin.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("name").GetString() == role);

    private static List<(string Permission, string Scope)> Grants(JsonElement role) =>
        [.. role.GetProperty("grants").EnumerateArray().Select(g => (g.GetProperty("permission").GetString()!, g.GetProperty("scope").GetString()!))];

    private async Task TakeStandingRolesAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.UserId.ToString()))!;
        Assert.True((await users.RemoveFromRolesAsync(user, await users.GetRolesAsync(user))).Succeeded);
    }

    private static async Task<JsonElement> MeAsync(ApiClient client) => await JsonOfAsync(await client.GetAsync("/api/v1/auth/me"));

    private static List<string> Strings(JsonElement of, string property) => [.. of.GetProperty(property).EnumerateArray().Select(e => e.GetString()!)];

    private static async Task ForbiddenAsync(HttpResponseMessage response) =>
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}

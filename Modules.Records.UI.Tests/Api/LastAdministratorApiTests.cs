using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3R, R14, against the real host: an agency that has an administrator on a day, today or a later one, keeps one on it,
/// whichever way the change comes (roles, the account, its agencies, a dated assignment, what a role holds) and whoever makes it. The
/// caller is a jurisdiction admin (Admin, with no home agency), who may change them all and is no administrator of the agency.
/// What a day counts is <c>LastAdministratorRuleTests</c>', and the turns two instances take <c>PostgresAccessChangeLockTests</c>'.
/// </summary>
public sealed class LastAdministratorApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task An_administrator_by_dates_stands_in_for_the_days_they_hold_it_and_the_refusal_names_the_first_one_after()
    {
        var (agency, today, caller) = await NewAgencyAsync("Acting Last Police");
        using var _ = caller;
        var last = await host.CreateUserAsync(RoleNames.Admin, agency);
        var acting = await host.CreateUserAsync(RoleNames.Officer, agency);
        await GivenAsync(caller, acting, RoleNames.Admin, today, today.AddDays(60));

        foreach (var response in await LetGoAsync(caller, last, agency))
        {
            var problem = await RefusedAsync(response, today.AddDays(61));
            Assert.StartsWith($"Acting Last Police (from {today.AddDays(61):yyyy-MM-dd}) would be left with no administrator",
                problem.GetProperty("detail").GetString());
        }
        Assert.Equal([RoleNames.Admin], RolesOf(agency, last));

        // With somebody from the day after, there is one on every day.
        var next = await host.CreateUserAsync(RoleNames.Officer, agency);
        await GivenAsync(caller, next, RoleNames.Admin, today.AddDays(61));
        await MadeAsync(caller.PutAsync($"/api/v1/users/{last.UserId}/roles", new { roles = new[] { RoleNames.Officer } }));
        Assert.Equal([RoleNames.Officer], RolesOf(agency, last));
    }

    [Fact]
    public async Task An_assignment_is_not_ended_revoked_or_cancelled_when_that_leaves_a_day_without_an_administrator()
    {
        // The agency's first administrators, each for a time: nobody was one after them, so giving them takes nothing away.
        var (agency, today, caller) = await NewAgencyAsync("Dated Last Police");
        using var _ = caller;
        var (first, second) = (await host.CreateUserAsync(RoleNames.Officer, agency), await host.CreateUserAsync(RoleNames.Officer, agency));
        var now = await GivenAsync(caller, first, RoleNames.Admin, today, today.AddDays(60));
        var later = await GivenAsync(caller, second, RoleNames.Admin, today.AddDays(61));

        await RefusedAsync(await EndAsync(now, today.AddDays(30)), today.AddDays(31));
        await RefusedAsync(await RevokeAsync(now), today);
        await RefusedAsync(await CancelAsync(now), today);
        await RefusedAsync(await CancelAsync(later), today.AddDays(61));
        await RefusedAsync(await EndAsync(later, today.AddDays(70)), today.AddDays(71));

        // Once somebody is one from the day after, the first may end then and the second not start at all.
        await GivenAsync(caller, await host.CreateUserAsync(RoleNames.Officer, agency), RoleNames.Admin, today.AddDays(31));
        var ended = await JsonOfAsync(await EndAsync(now, today.AddDays(30)));
        await MadeAsync(CancelAsync(later));
        await RefusedAsync(await RevokeAsync((now.Id, ended.GetProperty("version").GetInt64())), today);

        // A day without one already is not the change's doing: of two whose days end together, one may go.
        var (other, _, theirs) = await NewAgencyAsync("Other Dated Last Police");
        using var __ = theirs;
        var short1 = await GivenAsync(theirs, await host.CreateUserAsync(RoleNames.Officer, other), RoleNames.Admin, today, today.AddDays(10));
        await GivenAsync(theirs, await host.CreateUserAsync(RoleNames.Officer, other), RoleNames.Admin, today, today.AddDays(10));
        Assert.Equal(HttpStatusCode.OK, (await theirs.PostAsync($"/api/v1/role-assignments/{short1.Id}/revoke", new { expectedVersion = short1.Version })).StatusCode);

        Task<HttpResponseMessage> EndAsync((Guid Id, long Version) a, DateOnly on) =>
            caller.PostAsync($"/api/v1/role-assignments/{a.Id}/end", new { endsOn = on, expectedVersion = a.Version });
        Task<HttpResponseMessage> RevokeAsync((Guid Id, long Version) a) =>
            caller.PostAsync($"/api/v1/role-assignments/{a.Id}/revoke", new { expectedVersion = a.Version });
        Task<HttpResponseMessage> CancelAsync((Guid Id, long Version) a) =>
            caller.DeleteAsync($"/api/v1/role-assignments/{a.Id}?expectedVersion={a.Version}");
    }

    [Fact]
    public async Task A_standing_role_taken_away_beside_a_dated_one_of_their_own_counts_only_for_its_days()
    {
        var (agency, today, caller) = await NewAgencyAsync("Beside Last Police");
        using var _ = caller;
        var last = await host.CreateUserAsync(RoleNames.Admin, agency);
        await GivenAsync(caller, last, RoleNames.Admin, today, today.AddDays(10));
        var toOfficer = new { roles = new[] { RoleNames.Officer } };

        await RefusedAsync(await caller.PutAsync($"/api/v1/users/{last.UserId}/roles", toOfficer), today.AddDays(11));

        await GivenAsync(caller, last, RoleNames.Admin, today.AddDays(11));
        await MadeAsync(caller.PutAsync($"/api/v1/users/{last.UserId}/roles", toOfficer));
        Assert.Equal([RoleNames.Admin, RoleNames.Officer], RolesOf(agency, last).Order());
    }

    [Fact]
    public async Task Each_agency_of_the_person_keeps_its_administrator_and_the_refusal_names_the_one_that_would_not()
    {
        // The caller manages both agencies; the person is the home agency's second administrator, and the other's only one.
        var (home, today, caller) = await NewAgencyAsync("Home Last Police", "Second Last Police", out var second);
        using var _ = caller;
        await host.CreateUserAsync(RoleNames.Admin, home);
        var last = await host.CreateUserAsync(RoleNames.Admin, home);
        await host.AddMembershipAsync(last.UserId, second);

        foreach (var response in (await LetGoAsync(caller, last, home, second))
                     .Append(await caller.PutAsync($"/api/v1/users/{last.UserId}", Save(last, home, [RoleNames.Admin], agencies: []))))
        {
            var detail = (await RefusedAsync(response, today)).GetProperty("detail").GetString();
            Assert.StartsWith("Second Last Police would be left with no administrator", detail);
            Assert.DoesNotContain("Home Last Police", detail);
        }
        Assert.Equal([RoleNames.Admin], RolesOf(second, last));

        await host.CreateUserAsync(RoleNames.Admin, second, active: false); // who can sign in to nothing administers nothing
        await RefusedAsync(await caller.DeleteAsync($"/api/v1/users/{last.UserId}"), today);
        await host.CreateUserAsync(RoleNames.Admin, second);
        await MadeAsync(caller.PutAsync($"/api/v1/users/{last.UserId}", Save(last, home, [RoleNames.Admin], agencies: [])));
        Assert.Empty(RolesOf(second, last));
    }

    [Fact]
    public async Task A_role_does_not_lose_what_the_agencys_last_administrator_holds_by_it()
    {
        // The agency's only administrator, from ten days on, is one by a default role it gave more than its default holds.
        var (agency, today, caller) = await NewAgencyAsync("Role Last Police");
        using var _ = caller;
        const string role = RoleNames.Auditor;
        const string url = $"/api/v1/roles/{role}";
        var usual = await RoleAsync();
        var keeps = Held(usual).Concat([Permissions.AdminUsers, Permissions.AdminRoles, Permissions.ConfigRead]).Distinct().ToList();
        var version = (await JsonOfAsync(await caller.PutAsync($"{url}/grants", new
        {
            grants = Grants(keeps), expectedVersion = usual.GetProperty("version").GetInt64(), confirmRestrictedAccess = true,
        }))).GetProperty("version").GetInt64();
        await GivenAsync(caller, await host.CreateUserAsync(RoleNames.Officer, agency), role, today.AddDays(10));
        using var super = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Super, Guid.Empty));

        // Edited, reset by the agency or by Super, or imported from a file.
        var document = JsonNode.Parse(await (await caller.GetAsync("/api/v1/configuration/export")).Content.ReadAsStringAsync())!;
        var inFile = document["roles"]!.AsArray().Single(r => r!["role"]!.GetValue<string>() == role)!;
        inFile["permissions"] = new JsonArray([.. keeps.Where(p => p != Permissions.AdminRoles).Select(p => (JsonNode)p)]);
        var preview = await JsonOfAsync(await caller.PostAsync("/api/v1/configuration/import/preview", new { document }));
        var row = preview.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("section").GetString() == "roles");
        Assert.Equal("Refused", row.GetProperty("kind").GetString());
        Assert.StartsWith($"Role Last Police (from {today.AddDays(10):yyyy-MM-dd}) would be left with no administrator", row.GetProperty("reason").GetString());

        foreach (var lost in new[] { Permissions.AdminUsers, Permissions.AdminRoles })
            await RefusedAsync(await caller.PutAsync($"{url}/grants", new { grants = Grants(keeps.Where(p => p != lost)), expectedVersion = version }), today.AddDays(10));
        await RefusedAsync(await caller.PostAsync($"{url}/reset", new { expectedVersion = version, confirmRestrictedAccess = true }), today.AddDays(10));
        await RefusedAsync(await super.PostAsync($"/api/v1/agencies/{agency}/roles/{role}/reset"), today.AddDays(10));
        // Retiring it is refused for whoever holds it, whatever it holds (R5).
        Assert.Equal("role-in-use", Problem.Code(await Problem.ReadAsync(
            await caller.PostAsync($"{url}/retire", new { expectedVersion = version }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(version, (await RoleAsync()).GetProperty("version").GetInt64());

        // With somebody else from the first of those days on, what it holds is the agency's to change.
        await GivenAsync(caller, await host.CreateUserAsync(RoleNames.Officer, agency), RoleNames.Admin, today.AddDays(10));
        await JsonOfAsync(await super.PostAsync($"/api/v1/agencies/{agency}/roles/{role}/reset"));
        Assert.Equal(Held(usual).Order(), Held(await RoleAsync()).Order());

        async Task<JsonElement> RoleAsync() => (await JsonOfAsync(await caller.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == role);
        static List<string> Held(JsonElement of) => [.. of.GetProperty("grants").EnumerateArray().Select(g => g.GetProperty("permission").GetString()!)];
    }

    [Fact]
    public async Task Of_the_last_two_administrators_let_go_at_once_one_stays()
    {
        var (agency, today, caller) = await NewAgencyAsync("Two Last Police");
        using var _ = caller;
        var assignments = new List<(Guid Id, long Version)>();
        foreach (var user in new[] { await host.CreateUserAsync(RoleNames.Officer, agency), await host.CreateUserAsync(RoleNames.Officer, agency) })
            assignments.Add(await GivenAsync(caller, user, RoleNames.Admin, today));

        var responses = await Task.WhenAll(assignments.Select(a =>
            caller.PostAsync($"/api/v1/role-assignments/{a.Id}/revoke", new { expectedVersion = a.Version })));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        await RefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), today);
    }

    [Fact]
    public async Task An_administrator_who_is_a_Super_user_too_deletes_a_person_in_one_turn()
    {
        // The start-up setting that names the first Super user may name an agency's administrator, who keeps that role.
        var (agency, _, caller) = await NewAgencyAsync("Super Last Police");
        using var unused = caller;
        var both = await host.CreateUserAsync(RoleNames.Admin, agency);
        await MakeSuperAsync(both);
        var (last, officer) = (await host.CreateUserAsync(RoleNames.Admin, agency), await host.CreateUserAsync(RoleNames.Officer, agency));
        using var super = await host.SignedInAsync(both);

        // The request holds the turn, which the user service asks for when a Super user calls it from a page.
        await MadeAsync(super.DeleteAsync($"/api/v1/users/{officer.UserId}"));

        // They work in no agency, so they are not the administrator who is left.
        await RefusedAsync(await super.DeleteAsync($"/api/v1/users/{last.UserId}"), await host.AgencyTodayAsync(agency));
    }

    [Fact]
    public async Task A_refused_revocation_says_which_assignment_it_was_about()
    {
        var (agency, today, caller) = await NewAgencyAsync("Traced Last Police");
        using var _ = caller;
        var last = await host.CreateUserAsync(RoleNames.Officer, agency);
        var (id, version) = await GivenAsync(caller, last, RoleNames.Admin, today);
        var account = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(account.UserId, agency);
        using var other = await host.SignedInAsync(account);
        other.StateAgency(agency);

        await RefusedAsync(await other.PostAsync($"/api/v1/role-assignments/{id}/revoke", new { expectedVersion = version }), today);
        await RefusedAsync(await other.PostAsync($"/api/v1/role-assignments/{id}/end", new { endsOn = today, expectedVersion = version }), today.AddDays(1));
        await RefusedAsync(await other.DeleteAsync($"/api/v1/role-assignments/{id}?expectedVersion={version}"), today);

        var rows = (await host.AuditRowsOfAsync(account.UserId)).Where(r => r.RequestName?.EndsWith("RoleAssignmentCommand", StringComparison.Ordinal) == true);
        Assert.Equal(
            [("CancelRoleAssignmentCommand", AuditSubjects.RoleAssignment, id), ("EndRoleAssignmentCommand", AuditSubjects.RoleAssignment, id),
                ("RevokeRoleAssignmentCommand", AuditSubjects.RoleAssignment, id)],
            rows.Select(r => (r.RequestName!, r.RecordType, r.AggregateId)).Order());
    }

    // ---- Set-up ----

    private async Task MakeSuperAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(account.UserId.ToString()))!;
        Assert.True((await users.AddToRoleAsync(user, RoleNames.Super)).Succeeded);
    }

    private Task<(Guid Agency, DateOnly Today, ApiClient Caller)> NewAgencyAsync(string name) => NewAgencyAsync(name, null, out _);

    /// <summary>An agency with the default roles and nobody in it, and a jurisdiction admin signed in to work there and in <paramref name="other"/>.</summary>
    private Task<(Guid Agency, DateOnly Today, ApiClient Caller)> NewAgencyAsync(string name, string? other, out Guid otherId)
    {
        var (agency, beside) = (Guid.NewGuid(), Guid.NewGuid());
        otherId = beside;
        return MakeAsync();

        async Task<(Guid, DateOnly, ApiClient)> MakeAsync()
        {
            await host.EnsureAgencyAsync(agency, name: name, code: "LST");
            var account = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
            await host.AddMembershipAsync(account.UserId, agency);
            if (other is not null)
            {
                await host.EnsureAgencyAsync(beside, name: other, code: "SND");
                await host.AddMembershipAsync(account.UserId, beside);
            }
            var client = await host.SignedInAsync(account);
            client.StateAgency(agency);
            return (agency, await host.AgencyTodayAsync(agency), client);
        }
    }

    /// <summary>Every request that takes an administrator's standing role or their account away.</summary>
    private static async Task<List<HttpResponseMessage>> LetGoAsync(ApiClient caller, TestAccount user, Guid home, params Guid[] agencies) =>
    [
        await caller.PutAsync($"/api/v1/users/{user.UserId}/roles", new { roles = new[] { RoleNames.Officer } }),
        await caller.PutAsync($"/api/v1/users/{user.UserId}", Save(user, home, [RoleNames.Officer], agencies: agencies)),
        await caller.PutAsync($"/api/v1/users/{user.UserId}", Save(user, home, [RoleNames.Admin], isActive: false, agencies: agencies)),
        await caller.DeleteAsync($"/api/v1/users/{user.UserId}"),
    ];

    private static object Save(TestAccount user, Guid primary, string[] roles, bool isActive = true, Guid[]? agencies = null) => new
    {
        firstName = "Saved", lastName = "Tester", email = user.Email, isActive, primaryAgencyId = primary, roles, agencyIds = agencies ?? [],
    };

    private static object[] Grants(IEnumerable<string> permissions) => [.. permissions.Select(p => new { permission = p, scope = "agency" })];

    private static async Task<(Guid Id, long Version)> GivenAsync(ApiClient by, TestAccount to, string role, DateOnly from, DateOnly? until = null)
    {
        var given = await JsonOfAsync(await by.PostAsync($"/api/v1/personnel/{to.UserId}/roles",
            new { role, startsOn = from, endsOn = until, confirmRestrictedAccess = true }), HttpStatusCode.Created);
        return (given.GetProperty("id").GetGuid(), given.GetProperty("version").GetInt64());
    }

    private static async Task<JsonElement> RefusedAsync(HttpResponseMessage response, DateOnly from)
    {
        var problem = await Problem.ReadAsync(response, HttpStatusCode.Conflict);
        Assert.Equal((LastAdministratorRefusedException.Code, from.ToString("yyyy-MM-dd")), (Problem.Code(problem), problem.GetProperty("date").GetString()));
        return problem;
    }

    private static async Task MadeAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private IReadOnlyList<string> RolesOf(Guid agency, TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>().RolesOf(agency, account.UserId);
    }
}

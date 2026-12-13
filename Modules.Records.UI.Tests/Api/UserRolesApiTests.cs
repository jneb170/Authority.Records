using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3 PR 7b against the real host: <c>PUT /api/v1/users/{id}/roles</c> (<c>SetUserRolesCommand</c>), the
/// last-administrator rule on it and on the account's deactivation and deletion, the owner's rulings of 13 December (#702:
/// Q1 the reach of <c>admin.users</c>, Q2 a user who holds more, Q6 one's own account; about 14:29, #705: a role taken away
/// and a reactivation held to Q2's comparison), and Super's reset of an agency's role
/// (<c>POST /api/v1/agencies/{agencyId}/roles/{role}/reset</c>). Each test makes agencies of its own, with every role it uses
/// stored as its default list, so a change to one never reaches another test.
/// </summary>
public sealed class UserRolesApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly string[] Roles =
        [RoleNames.Admin, RoleNames.Command, RoleNames.Officer, RoleNames.Supervisor, RoleNames.Records, RoleNames.InvestigationsSupervisor];

    private async Task<Guid> AgencyAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[..3].ToUpperInvariant());
        foreach (var role in Roles)
            await GrantAsync(agency, role, RolePermissions.For(role));
        return agency;
    }

    private Task GrantAsync(Guid agency, string role, IEnumerable<string> permissions) =>
        host.SetAgencyRolePermissionsAsync(agency, role, permissions.Where(p => !Permissions.IsJurisdictionLevel(p)).ToArray());

    private async Task<TestAccount> UserAsync(string role, Guid agency, params Guid[] alsoIn)
    {
        var account = await host.CreateUserAsync(role, agency);
        foreach (var other in alsoIn)
            await host.AddMembershipAsync(account.UserId, other);
        return account;
    }

    /// <summary>A jurisdiction admin (Admin, no home agency) who is a member of <paramref name="agency"/> only, so works there.</summary>
    private async Task<TestAccount> JurisdictionAdminAsync(Guid agency)
    {
        var account = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(account.UserId, agency);
        return account;
    }

    private async Task<List<string>> RolesOfAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return [.. (await users.GetRolesAsync((await users.FindByIdAsync(userId.ToString()))!)).Order(StringComparer.Ordinal)];
    }

    private async Task AddRoleAsync(Guid userId, string role)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(userId.ToString()))!, role)).Succeeded);
    }

    private async Task DeactivateAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString()))!;
        user.IsActive = false;
        Assert.True((await users.UpdateAsync(user)).Succeeded);
    }

    private async Task<ApplicationUser?> StoredAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId.ToString());
    }

    private static object RolesBody(params string[] roles) => new { roles };

    private static object Save(TestAccount user, Guid primary, string[] roles, bool isActive = true) =>
        new { firstName = "Saved", lastName = "Tester", email = user.Email, isActive, primaryAgencyId = primary, roles, agencyIds = Array.Empty<Guid>() };

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await Problem.ReadAsync(response, status);
        Assert.Equal(code, Problem.Code(problem));
        return problem.GetProperty("detail").GetString()!;
    }

    [Fact]
    public async Task The_roles_route_answers_401_403_antiforgery_400_and_one_404_for_a_user_out_of_reach()
    {
        var agency = await AgencyAsync("Gate Police");
        var other = await AgencyAsync("Far Police");
        var target = await UserAsync(RoleNames.Officer, agency);
        var url = $"/api/v1/users/{target.UserId}/roles";

        using (var anonymous = host.NewClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsync(url, RolesBody(RoleNames.Officer))).StatusCode);

        using (var officer = await host.SignedInAsync(await UserAsync(RoleNames.Officer, agency)))
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.PutAsync(url, RolesBody(RoleNames.Officer, RoleNames.Records))).StatusCode);

        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Put, url, RolesBody(RoleNames.Officer, RoleNames.Records), withToken: false), HttpStatusCode.BadRequest)));

        var empty = await Problem.ReadAsync(await admin.PutAsync(url, RolesBody()), HttpStatusCode.BadRequest);
        Assert.True(empty.GetProperty("errors").TryGetProperty("Roles", out _));
        var unknown = await Problem.ReadAsync(await admin.PutAsync(url, RolesBody(RoleNames.Officer, "officer", RoleNames.Super)), HttpStatusCode.BadRequest);
        Assert.Contains("These are not roles a user can be given", unknown.GetProperty("errors").GetProperty("Roles")[0].GetString());

        // Another agency's user, a jurisdiction admin (Super's to manage) and nobody: one 404, before any other check.
        var elsewhere = await UserAsync(RoleNames.Officer, other);
        var jurisdictionAdmin = await JurisdictionAdminAsync(agency);
        foreach (var id in new[] { elsewhere.UserId, jurisdictionAdmin.UserId, Guid.NewGuid() })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
                await admin.PutAsync($"/api/v1/users/{id}/roles", RolesBody("NotARole")), HttpStatusCode.NotFound)));

        Assert.Equal([RoleNames.Officer], await RolesOfAsync(target.UserId));
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(elsewhere.UserId));
    }

    [Fact]
    public async Task Roles_are_set_under_D27_and_D37_and_a_change_ends_the_users_sessions()
    {
        var agency = await AgencyAsync("Set Police");
        var adminAccount = await UserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var target = await UserAsync(RoleNames.Officer, agency);
        var stamp = (await StoredAsync(target.UserId))!.SecurityStamp;

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{target.UserId}/roles", RolesBody(RoleNames.Officer, RoleNames.Supervisor))).StatusCode);
        Assert.Equal([RoleNames.Officer, RoleNames.Supervisor], await RolesOfAsync(target.UserId));
        Assert.NotEqual(stamp, (await StoredAsync(target.UserId))!.SecurityStamp);
        // The role writer's change is in the account audit under the administrator, joined to the request's own row.
        var rows = await host.AuditRowsOfAsync(adminAccount.UserId);
        var granted = Assert.Single(rows, r => r.ActionType == AccountActions.RoleGranted);
        Assert.Equal((AuditCategories.Account, AuditSources.Api), (granted.Category, granted.Source));
        Assert.Contains(rows, r => r.Id != granted.Id && r.CorrelationId == granted.CorrelationId && r.Category != AuditCategories.Account);

        // Nobody changes their own roles (D27).
        Assert.Equal(UserRoleAssignmentRule.OwnRoles, await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{adminAccount.UserId}/roles", RolesBody(RoleNames.Admin, RoleNames.Records)),
            HttpStatusCode.Forbidden, "forbidden"));

        // Nobody gives what they do not hold there (D37): this agency's Admin no longer holds case.supervise.
        await GrantAsync(agency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise));
        Assert.Contains(Permissions.CaseSupervise, await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{target.UserId}/roles", RolesBody(RoleNames.Officer, RoleNames.InvestigationsSupervisor)),
            HttpStatusCode.Forbidden, "forbidden"));

        // Taking Supervisor away is allowed: the target's roles, Officer and Supervisor, compared together, grant nothing the
        // administrator lacks (the ruling of about 14:29, #705, holds it to Q2's comparison; the refusal is tested below).
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{target.UserId}/roles", RolesBody(RoleNames.Officer))).StatusCode);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(target.UserId));
    }

    [Fact]
    public async Task Restricted_access_given_is_recorded_first_under_the_requests_correlation()
    {
        var agency = await AgencyAsync("Warn Roles Police");
        var adminAccount = await UserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var target = await UserAsync(RoleNames.Officer, agency);
        Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Supervisor));
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Admin));

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{target.UserId}/roles", RolesBody(RoleNames.Officer, RoleNames.Supervisor))).StatusCode);

        var rows = await host.AuditRowsOfAsync(adminAccount.UserId);
        var warning = Assert.Single(rows, r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        Assert.Equal((AuditCategories.Account, "Warning", "UserRoleAssigned", agency, AuditSources.Api),
            (warning.Category, warning.Severity, warning.EventType, warning.AgencyId!.Value, warning.Source));
        Assert.Contains(target.UserId.ToString(), warning.Payload);
        Assert.Contains(Permissions.RestrictedJuvenile, warning.Message);
        // Joined to the request that gave it: the request's own row carries the same correlation.
        Assert.Contains(rows, r => r.Id != warning.Id && r.CorrelationId == warning.CorrelationId
                                   && r.ActionType != UserRoleAssignmentRule.RestrictedAccessGivenAction);
    }

    [Fact]
    public async Task An_agencys_last_administrator_keeps_their_role_their_account_and_its_active_state()
    {
        // The caller is a jurisdiction admin (Admin, no home agency): they hold what the target holds and do not count (R14).
        var agency = await AgencyAsync("Last Police");
        using var caller = await host.SignedInAsync(await JurisdictionAdminAsync(agency));
        var last = await UserAsync(RoleNames.Admin, agency);
        await host.AddMembershipAsync(last.UserId, agency);
        // An inactive Admin does not count either.
        await host.CreateUserAsync(RoleNames.Admin, agency, active: false);

        var detail = await RefusedAsync(await caller.PutAsync($"/api/v1/users/{last.UserId}/roles", RolesBody(RoleNames.Officer)),
            HttpStatusCode.Conflict, LastAdministratorRefusedException.Code);
        Assert.StartsWith("Last Police would be left with no administrator", detail);
        await RefusedAsync(await caller.PutAsync($"/api/v1/users/{last.UserId}", Save(last, agency, [RoleNames.Admin], isActive: false)),
            HttpStatusCode.Conflict, LastAdministratorRefusedException.Code);
        await RefusedAsync(await caller.DeleteAsync($"/api/v1/users/{last.UserId}"), HttpStatusCode.Conflict, LastAdministratorRefusedException.Code);
        // The update request refuses a role taken away the same way, before anything is saved.
        await RefusedAsync(await caller.PutAsync($"/api/v1/users/{last.UserId}", Save(last, agency, [RoleNames.Officer])),
            HttpStatusCode.Conflict, LastAdministratorRefusedException.Code);
        Assert.Equal([RoleNames.Admin], await RolesOfAsync(last.UserId));
        Assert.True((await StoredAsync(last.UserId))!.IsActive);
        Assert.Equal("Admin", (await StoredAsync(last.UserId))!.FirstName);

        // With a second administrator, each is made.
        await UserAsync(RoleNames.Admin, agency);
        Assert.Equal(HttpStatusCode.NoContent,
            (await caller.PutAsync($"/api/v1/users/{last.UserId}/roles", RolesBody(RoleNames.Officer, RoleNames.Admin))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await caller.PutAsync($"/api/v1/users/{last.UserId}", Save(last, agency, [RoleNames.Admin, RoleNames.Officer], isActive: false))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await caller.DeleteAsync($"/api/v1/users/{last.UserId}")).StatusCode);
        Assert.Null(await StoredAsync(last.UserId));
    }

    [Fact]
    public async Task User_administration_reaches_only_the_agencies_where_the_administrator_holds_admin_users()
    {
        // Q1: the administrator (Command, which this agency lets manage users) belongs to both agencies, but in Other Command
        // keeps its default, without admin.users. (Admin always holds admin.users, so it cannot show this.)
        Assert.DoesNotContain(Permissions.AdminUsers, RolePermissions.For(RoleNames.Command));
        var mine = await AgencyAsync("Reach Police");
        var other = await AgencyAsync("Unreached Police");
        await GrantAsync(mine, RoleNames.Command, RolePermissions.For(RoleNames.Admin));
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Command, mine, other));
        admin.StateAgency(mine);
        var onlyThere = await UserAsync(RoleNames.Officer, other);
        var shared = await UserAsync(RoleNames.Officer, mine, other);

        var list = await JsonOfAsync(await admin.GetAsync("/api/v1/users?pageSize=100"));
        var ids = list.GetProperty("items").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()).ToList();
        Assert.DoesNotContain(onlyThere.UserId, ids);
        Assert.Contains(shared.UserId, ids);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/users/{onlyThere.UserId}")).StatusCode);

        var options = await JsonOfAsync(await admin.GetAsync("/api/v1/users/options"));
        var canGrant = options.GetProperty("agencies").EnumerateArray()
            .ToDictionary(a => a.GetProperty("id").GetGuid(), a => a.GetProperty("canGrant").GetBoolean());
        Assert.True(canGrant[mine]);
        Assert.False(canGrant[other]);

        // A role for the shared user reaches into Other, where they do not manage users: refused (D37 within Q1's reach).
        Assert.Contains("an agency where you don't manage users", await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{shared.UserId}/roles", RolesBody(RoleNames.Officer, RoleNames.Records)),
            HttpStatusCode.Forbidden, "forbidden"));
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(shared.UserId));
    }

    [Fact]
    public async Task A_user_who_holds_more_is_not_deactivated_or_deleted_and_nor_is_ones_own_account_but_either_is_unlocked()
    {
        var agency = await AgencyAsync("Holds Police");
        await GrantAsync(agency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise));
        var adminAccount = await UserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var supervisor = await UserAsync(RoleNames.InvestigationsSupervisor, agency);

        // Q2: the user's role grants case.supervise, which the administrator does not hold.
        Assert.Equal(UserRoleAssignmentRule.HoldsMore, await RefusedAsync(await admin.PutAsync($"/api/v1/users/{supervisor.UserId}",
            Save(supervisor, agency, [RoleNames.InvestigationsSupervisor], isActive: false)), HttpStatusCode.Forbidden, "forbidden"));
        Assert.Equal(UserRoleAssignmentRule.HoldsMore, await RefusedAsync(
            await admin.DeleteAsync($"/api/v1/users/{supervisor.UserId}"), HttpStatusCode.Forbidden, "forbidden"));
        Assert.True((await StoredAsync(supervisor.UserId))!.IsActive);
        // Unlocking needs no such check.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{supervisor.UserId}/unlock")).StatusCode);

        // Q6: not one's own account, whatever it holds.
        Assert.Equal(UserAccountRefusals.OwnDeactivation, await RefusedAsync(await admin.PutAsync($"/api/v1/users/{adminAccount.UserId}",
            Save(adminAccount, agency, [RoleNames.Admin], isActive: false)), HttpStatusCode.Forbidden, "forbidden"));
        Assert.Equal(UserAccountRefusals.OwnDeletion, await RefusedAsync(
            await admin.DeleteAsync($"/api/v1/users/{adminAccount.UserId}"), HttpStatusCode.Forbidden, "forbidden"));
        Assert.NotNull(await StoredAsync(adminAccount.UserId));
    }

    [Fact]
    public async Task A_user_who_holds_more_loses_no_role_and_is_not_reactivated_until_the_administrator_holds_it_too()
    {
        // The owner's ruling of 13 December, about 14:29 (#705): the supervisor's role grants case.supervise, which the
        // administrator does not hold, so no role is taken away from them by either request, nor are they reactivated.
        var agency = await AgencyAsync("Keeps Police");
        await GrantAsync(agency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise));
        var adminAccount = await UserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var supervisor = await UserAsync(RoleNames.InvestigationsSupervisor, agency);
        await AddRoleAsync(supervisor.UserId, RoleNames.Officer);

        Assert.Equal(UserRoleAssignmentRule.HoldsMoreRoleTakenAway, await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{supervisor.UserId}/roles", RolesBody(RoleNames.Officer)),
            HttpStatusCode.Forbidden, "forbidden"));
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreRoleTakenAway, await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{supervisor.UserId}", Save(supervisor, agency, [RoleNames.InvestigationsSupervisor])),
            HttpStatusCode.Forbidden, "forbidden"));
        Assert.Equal([RoleNames.InvestigationsSupervisor, RoleNames.Officer], await RolesOfAsync(supervisor.UserId));
        Assert.Equal(RoleNames.InvestigationsSupervisor, (await StoredAsync(supervisor.UserId))!.FirstName); // the update saved nothing

        await DeactivateAsync(supervisor.UserId);
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreReactivated, await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{supervisor.UserId}",
                Save(supervisor, agency, [RoleNames.InvestigationsSupervisor, RoleNames.Officer])),
            HttpStatusCode.Forbidden, "forbidden"));
        Assert.False((await StoredAsync(supervisor.UserId))!.IsActive);

        // Each refusal is recorded as one, naming the user.
        var rows = (await host.AuditRowsOfAsync(adminAccount.UserId))
            .Where(r => r.AggregateId == supervisor.UserId && r.RequestName is "SetUserRolesCommand" or "UpdateUserAccountCommand")
            .ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(AuditOutcomes.Denied, r.Outcome));

        // Once the administrator holds what the supervisor holds, both are made.
        await GrantAsync(agency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{supervisor.UserId}",
            Save(supervisor, agency, [RoleNames.InvestigationsSupervisor, RoleNames.Officer]))).StatusCode);
        Assert.True((await StoredAsync(supervisor.UserId))!.IsActive);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{supervisor.UserId}/roles", RolesBody(RoleNames.Officer))).StatusCode);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(supervisor.UserId));
    }

    [Fact]
    public async Task Super_resets_an_agencys_role_to_its_default_and_nobody_else_can()
    {
        var agency = await AgencyAsync("Reset Police");
        // Nobody in the agency holds audit.read any more, so nobody there can give it back (D37).
        foreach (var role in Roles)
            await GrantAsync(agency, role, RolePermissions.For(role).Where(p => p != Permissions.AuditRead));
        var url = $"/api/v1/agencies/{agency}/roles/{RoleNames.Command}/reset";

        using (var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency)))
            Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync(url)).StatusCode);

        var superAccount = await host.CreateUserAsync(RoleNames.Super, Guid.Empty);
        using var super = await host.SignedInAsync(superAccount);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await super.SendAsync(HttpMethod.Post, url, null, withToken: false), HttpStatusCode.BadRequest)));
        Assert.Equal(HttpStatusCode.NotFound, (await super.PostAsync($"/api/v1/agencies/{Guid.NewGuid()}/roles/{RoleNames.Command}/reset")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsync($"/api/v1/agencies/{agency}/roles/{RoleNames.Super}/reset")).StatusCode);

        var reset = await super.PostAsync(url);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(RoleNames.Command, (await JsonOfAsync(reset)).GetProperty("role").GetString());

        // The agency's Command role follows its default again, audit.read included, read as every request reads it (the
        // reset drops the agency's cached roles itself).
        using var scope = host.Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        Assert.Contains(Permissions.AuditRead, roles.For(agency, RoleNames.Command));
        Assert.Equal(RolePermissions.For(RoleNames.Command).Where(p => !Permissions.IsJurisdictionLevel(p)).Order(StringComparer.Ordinal),
            roles.For(agency, RoleNames.Command).Order(StringComparer.Ordinal));

        // Its row names the agency (Super works in none), and the role's change is recorded in that agency's trail.
        var rows = await host.AuditRowsOfAsync(superAccount.UserId);
        Assert.Single(rows, r => r.Category != AuditCategories.Change && r.AggregateId == agency);
        Assert.Contains(rows, r => r.Category == AuditCategories.Change && r.AgencyId == agency);
    }
}

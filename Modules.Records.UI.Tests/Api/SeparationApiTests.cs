using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3 PR 7c (D27) against the real host: <c>GET /api/v1/separation-rules</c> and a rule's users in conflict,
/// <c>PUT /api/v1/separation-rules/{id}</c>, <c>POST</c> and <c>DELETE /api/v1/permission-conflicts</c>; the
/// <c>user-admin-restricted</c> mode and an agency's pair on the role saves and the user saves; and the owner's ruling of 13
/// December, about 16:09 (Q3): a reactivation that gives back restricted access is recorded as a role given is, or refused under
/// Enforce. Each test makes agencies of its own, with every role it uses stored as its default list, so a change to one never
/// reaches another test.
/// </summary>
public sealed class SeparationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly string[] Roles =
        [RoleNames.Admin, RoleNames.Command, RoleNames.Officer, RoleNames.Supervisor, RoleNames.Records, RoleNames.Dispatcher];

    private async Task<Guid> AgencyAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[..3].ToUpperInvariant());
        foreach (var role in Roles)
            await GrantAsync(agency, role, RolePermissions.For(role));
        return agency;
    }

    private Task GrantAsync(Guid agency, string role, IEnumerable<string> permissions) =>
        host.SetAgencyRolePermissionsAsync(agency, role, permissions.Where(p => !Permissions.IsJurisdictionLevel(p)).Distinct().ToArray());

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await Problem.ReadAsync(response, status);
        Assert.Equal(code, Problem.Code(problem));
        return problem.GetProperty("detail").GetString()!;
    }

    private static async Task<JsonElement> RuleAsync(ApiClient client, string id) =>
        (await JsonOfAsync(await client.GetAsync("/api/v1/separation-rules"))).GetProperty("rules").EnumerateArray()
            .Single(r => r.GetProperty("id").GetString() == id);

    private static async Task<HttpResponseMessage> SetModeAsync(ApiClient client, string id, string mode) =>
        await client.PutAsync($"/api/v1/separation-rules/{id}", new { mode });

    private static async Task<JsonElement> RoleOfAsync(ApiClient client, string role) =>
        (await JsonOfAsync(await client.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == role);

    /// <summary>Puts <paramref name="role"/>'s grants as listed, with <paramref name="added"/> at agency scope and <paramref name="removed"/> gone.</summary>
    private static async Task<HttpResponseMessage> ChangeRoleAsync(ApiClient client, string role, string[] added, string[]? removed = null)
    {
        var current = await RoleOfAsync(client, role);
        var grants = current.GetProperty("grants").EnumerateArray()
            .Select(g => (Permission: g.GetProperty("permission").GetString()!, Scope: g.GetProperty("scope").GetString()!))
            .Where(g => removed is null || !removed.Contains(g.Permission))
            .Concat(added.Select(p => (Permission: p, Scope: "agency")))
            .Select(g => (object)new { permission = g.Permission, scope = g.Scope })
            .ToArray();
        return await client.PutAsync($"/api/v1/roles/{role}/grants", new { grants, expectedVersion = current.GetProperty("version").GetInt64() });
    }

    private async Task<List<string>> RolesOfAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return [.. (await users.GetRolesAsync((await users.FindByIdAsync(userId.ToString()))!)).Order(StringComparer.Ordinal)];
    }

    private async Task<bool> IsActiveAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId.ToString()))!.IsActive;
    }

    private static object Save(TestAccount user, Guid primary, string[] roles, bool isActive) =>
        new { firstName = "Saved", lastName = "Tester", email = user.Email, isActive, primaryAgencyId = primary, roles, agencyIds = Array.Empty<Guid>() };

    [Fact]
    public async Task The_routes_answer_401_403_antiforgery_400_and_404()
    {
        var agency = await AgencyAsync("Gate Separation Police");
        using (var anonymous = host.NewClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/separation-rules")).StatusCode);
        using (var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/separation-rules")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SetModeAsync(officer, SeparationRules.UserAdminRestricted, "Enforce")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync("/api/v1/permission-conflicts",
                new { first = Permissions.IncidentWrite, second = Permissions.IncidentApprove })).StatusCode);
        }

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await admin.SendAsync(HttpMethod.Put,
            $"/api/v1/separation-rules/{SeparationRules.UserAdminRestricted}", new { mode = "Enforce" }, withToken: false), HttpStatusCode.BadRequest)));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await admin.SendAsync(HttpMethod.Post,
            "/api/v1/permission-conflicts", new { first = Permissions.IncidentWrite, second = Permissions.IncidentApprove }, withToken: false),
            HttpStatusCode.BadRequest)));

        // A fixed rule, a mode a rule does not have, a rule that keeps no permissions apart, and pairs that are not two
        // agency permissions.
        foreach (var refused in new[]
                 {
                     await SetModeAsync(admin, SeparationRules.NoSelfAssignment, "Off"),
                     await SetModeAsync(admin, SeparationRules.UserAdminRestricted, "Strict"),
                     await SetModeAsync(admin, SeparationRules.AuthorApprover, "Warn"),
                     await SetModeAsync(admin, "no-such-rule", "Off"),
                     await admin.GetAsync($"/api/v1/separation-rules/{SeparationRules.AuthorApprover}/users"),
                     await admin.PostAsync("/api/v1/permission-conflicts", new { first = Permissions.IncidentRead, second = Permissions.IncidentRead }),
                     await admin.PostAsync("/api/v1/permission-conflicts", new { first = Permissions.SuperJurisdictions, second = Permissions.IncidentRead }),
                     await admin.PostAsync("/api/v1/permission-conflicts", new { first = Permissions.IncidentRead, second = Permissions.IncidentWrite, mode = "Always" }),
                 })
            Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.BadRequest)));

        // One 404 for a pair the agency does not have, whatever the route.
        var missing = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await SetModeAsync(admin, missing.ToString(), "Enforce")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/separation-rules/{missing}/users")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/v1/permission-conflicts/{missing}")).StatusCode);
    }

    [Fact]
    public async Task The_rules_list_their_modes_and_who_is_in_conflict_and_a_page_names_the_users()
    {
        var agency = await AgencyAsync("List Separation Police");
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);

        var rules = (await JsonOfAsync(await admin.GetAsync("/api/v1/separation-rules"))).GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal(
            [
                (SeparationRules.NoSelfAssignment, "fixed", SeparationRules.Always),
                (SeparationRules.AuthorApprover, "on-off", SeparationRules.On),
                (SeparationRules.ClosureRequesterApprover, "on-off", SeparationRules.On),
                (SeparationRules.UserAdminRestricted, "mode", SeparationModes.Warn),
            ],
            rules.Select(r => (r.GetProperty("id").GetString(), r.GetProperty("kind").GetString(), r.GetProperty("mode").GetString())).ToList());
        var restricted = rules[3];
        Assert.Equal(0, restricted.GetProperty("usersInConflict").GetInt32());
        Assert.Empty(restricted.GetProperty("rolesInConflict").EnumerateArray());

        // The Admin role given restricted.juvenile (by the store, as an agency could before the rule): it and its active holder
        // are in conflict; an inactive holder is not counted.
        await GrantAsync(agency, RoleNames.Admin, [.. RolePermissions.For(RoleNames.Admin), Permissions.RestrictedJuvenile]);
        await host.CreateUserAsync(RoleNames.Admin, agency, active: false);
        restricted = await RuleAsync(admin, SeparationRules.UserAdminRestricted);
        var role = Assert.Single(restricted.GetProperty("rolesInConflict").EnumerateArray());
        Assert.Equal(RoleNames.Admin, role.GetProperty("role").GetString());
        Assert.Equal([Permissions.RestrictedJuvenile], role.GetProperty("sideB").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(1, restricted.GetProperty("usersInConflict").GetInt32());

        var page = await JsonOfAsync(await admin.GetAsync($"/api/v1/separation-rules/{SeparationRules.UserAdminRestricted}/users"));
        var user = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(adminAccount.UserId, user.GetProperty("userId").GetGuid());
        Assert.Equal([Permissions.AdminRoles, Permissions.AdminUsers], user.GetProperty("sideA").EnumerateArray().Select(p => p.GetString()));
        var row = (await host.AuditRowsOfAsync(adminAccount.UserId))
            .First(r => r.RequestName == "GetSeparationRuleUsersQuery" && r.Outcome == AuditOutcomes.Succeeded);
        // One user shown: the row names them itself.
        Assert.Equal((AuditSubjects.User, adminAccount.UserId, 1), (row.RecordType, row.AggregateId, row.SubjectCount));

        // Off lists no one.
        Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, SeparationModes.Off)).StatusCode);
        restricted = await RuleAsync(admin, SeparationRules.UserAdminRestricted);
        Assert.Equal((SeparationModes.Off, 0), (restricted.GetProperty("mode").GetString(), restricted.GetProperty("usersInConflict").GetInt32()));
        Assert.Empty((await JsonOfAsync(await admin.GetAsync($"/api/v1/separation-rules/{SeparationRules.UserAdminRestricted}/users")))
            .GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Somebody_whose_roles_conflict_from_a_later_day_is_listed_from_that_day()
    {
        // Roadmap 1.3R PR 5b: a role given for dates to come.
        var agency = await AgencyAsync("Later Separation Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var second = await host.CreateUserAsync(RoleNames.Admin, agency);
        await JsonOfAsync(await admin.PostAsync($"/api/v1/personnel/{second.UserId}/roles",
            new { role = RoleNames.Records, startsOn = today.AddDays(9), endsOn = today.AddDays(12), confirmRestrictedAccess = true }), HttpStatusCode.Created);

        Assert.Equal(1, (await RuleAsync(admin, SeparationRules.UserAdminRestricted)).GetProperty("usersInConflict").GetInt32());
        var user = Assert.Single((await JsonOfAsync(await admin.GetAsync($"/api/v1/separation-rules/{SeparationRules.UserAdminRestricted}/users")))
            .GetProperty("items").EnumerateArray());
        Assert.Equal((second.UserId, today.AddDays(9).ToString("yyyy-MM-dd")), (user.GetProperty("userId").GetGuid(), user.GetProperty("from").GetString()));
        Assert.Equal([RoleNames.Admin, RoleNames.Records], user.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Order());
        Assert.Contains(Permissions.RestrictedJuvenile, user.GetProperty("sideB").EnumerateArray().Select(p => p.GetString()));
    }

    [Fact]
    public async Task An_on_off_rule_is_set_through_its_setting_with_that_settings_permission_as_well()
    {
        var agency = await AgencyAsync("Setting Separation Police");
        // A role editor who is no settings administrator: Command given admin.roles only.
        await GrantAsync(agency, RoleNames.Command, [.. RolePermissions.For(RoleNames.Command), Permissions.AdminRoles]);
        Assert.DoesNotContain(Permissions.AdminConfig, RolePermissions.For(RoleNames.Command));
        using (var editor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency)))
        {
            Assert.Contains("admin.config", await RefusedAsync(
                await SetModeAsync(editor, SeparationRules.AuthorApprover, SeparationRules.Off), HttpStatusCode.Forbidden, "forbidden"));
            Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(editor, SeparationRules.UserAdminRestricted, SeparationModes.Enforce)).StatusCode);
        }

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        foreach (var id in new[] { SeparationRules.AuthorApprover, SeparationRules.ClosureRequesterApprover })
        {
            var set = await JsonOfAsync(await SetModeAsync(admin, id, SeparationRules.Off));
            Assert.Equal((id, SeparationRules.Off), (set.GetProperty("id").GetString(), set.GetProperty("mode").GetString()));
            Assert.Equal(SeparationRules.Off, (await RuleAsync(admin, id)).GetProperty("mode").GetString());
        }
        Assert.Equal(SeparationModes.Enforce, (await RuleAsync(admin, SeparationRules.UserAdminRestricted)).GetProperty("mode").GetString());

        // The settings say the same: the approval paths read them.
        var settings = (await JsonOfAsync(await admin.GetAsync("/api/v1/configuration/settings"))).ToString();
        Assert.Contains(ReportApprovalModes.SelfApproval, settings);
        Assert.Contains(CaseClosureApprovalModes.SelfApproval, settings);
    }

    [Fact]
    public async Task Under_Enforce_a_role_save_that_adds_to_a_conflict_is_refused_and_one_that_leaves_it_is_not()
    {
        var agency = await AgencyAsync("Enforce Roles Police");
        // The Admin role holds restricted.juvenile from before the agency enforced, so its holder may give it (D37).
        await GrantAsync(agency, RoleNames.Admin, [.. RolePermissions.For(RoleNames.Admin), Permissions.RestrictedJuvenile]);
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, SeparationModes.Enforce)).StatusCode);

        // Giving admin.users to the records clerk's role, which holds restricted.juvenile, adds to a conflict.
        var refused = await Problem.ReadAsync(await ChangeRoleAsync(admin, RoleNames.Records, [Permissions.AdminUsers]), HttpStatusCode.Forbidden);
        Assert.Equal((SeparationOfDutiesRefusedException.Code, SeparationRules.UserAdminRestricted),
            (Problem.Code(refused), refused.GetProperty("rule").GetString()));
        Assert.DoesNotContain((await RoleOfAsync(admin, RoleNames.Records)).GetProperty("grants").EnumerateArray(),
            g => g.GetProperty("permission").GetString() == Permissions.AdminUsers);

        // So does giving restricted.juvenile to a role with no restricted access whose holder administers users through
        // another role: the Analyst role, held by a dispatcher whose role here runs no lookups and was given admin.users.
        Assert.Empty(RolePermissions.For(RoleNames.Analyst).Where(RolePermissions.RestrictedAccess.Contains));
        await GrantAsync(agency, RoleNames.Dispatcher, [.. RolePermissions.For(RoleNames.Dispatcher).Except([Permissions.LookupRun]), Permissions.AdminUsers]);
        var both = await host.CreateUserAsync(RoleNames.Dispatcher, agency);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(both.UserId.ToString()))!, RoleNames.Analyst)).Succeeded);
        }
        Assert.Contains("1 user who holds the Crime analyst role", await RefusedAsync(
            await ChangeRoleAsync(admin, RoleNames.Analyst, [Permissions.RestrictedJuvenile]), HttpStatusCode.Forbidden,
            SeparationOfDutiesRefusedException.Code));

        // A save that leaves the Admin role's conflict as it is goes through.
        Assert.Equal(HttpStatusCode.OK, (await ChangeRoleAsync(admin, RoleNames.Admin, [], [Permissions.NameMerge])).StatusCode);

        var denied = (await host.AuditRowsOfAsync(adminAccount.UserId))
            .Where(r => r.RequestName == "SetAgencyRoleGrantsCommand" && r.Outcome == AuditOutcomes.Denied)
            .ToList();
        Assert.Equal(2, denied.Count);
    }

    [Fact]
    public async Task An_agency_pair_is_listed_enforced_and_removed_and_each_change_is_recorded()
    {
        var agency = await AgencyAsync("Pair Police");
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);

        var added = await JsonOfAsync(await admin.PostAsync("/api/v1/permission-conflicts",
            new { first = Permissions.IncidentWrite, second = Permissions.IncidentApprove }), HttpStatusCode.Created);
        var id = added.GetProperty("id").GetGuid();
        Assert.Equal((Permissions.IncidentApprove, Permissions.IncidentWrite, SeparationModes.Warn),
            (added.GetProperty("first").GetString(), added.GetProperty("second").GetString(), added.GetProperty("mode").GetString()));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await admin.PostAsync("/api/v1/permission-conflicts",
            new { first = Permissions.IncidentApprove, second = Permissions.IncidentWrite }), HttpStatusCode.BadRequest)));

        // Listed after the catalogue's rules, with the default roles that hold both.
        var pair = await RuleAsync(admin, id.ToString("D"));
        Assert.Equal(("agency-pair", SeparationModes.Warn), (pair.GetProperty("kind").GetString(), pair.GetProperty("mode").GetString()));
        Assert.Contains(RoleNames.Supervisor, pair.GetProperty("rolesInConflict").EnumerateArray().Select(r => r.GetProperty("role").GetString()));

        // Enforced: the Officer's role, which writes reports, is not also given their approval.
        Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, id.ToString("D"), SeparationModes.Enforce)).StatusCode);
        var refused = await Problem.ReadAsync(await ChangeRoleAsync(admin, RoleNames.Officer, [Permissions.IncidentApprove]), HttpStatusCode.Forbidden);
        Assert.Equal(id.ToString("D"), refused.GetProperty("rule").GetString());

        // Removed: the same grant goes through.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/permission-conflicts/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChangeRoleAsync(admin, RoleNames.Officer, [Permissions.IncidentApprove])).StatusCode);

        var changes = (await host.AuditRowsOfAsync(adminAccount.UserId))
            .Where(r => r.ActionType is "PairAdded" or "PairModeChanged" or "PairRemoved").ToList();
        Assert.Equal(["PairAdded", "PairModeChanged", "PairRemoved"], changes.OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id).Select(r => r.ActionType));
        Assert.All(changes, r => Assert.Equal(agency, r.AgencyId));
    }

    [Fact]
    public async Task Super_resets_a_role_under_the_agencys_rules_and_cannot_put_a_holder_in_a_conflict_the_agency_enforces()
    {
        // Super's reset reads the agency's rules in the agency's jurisdiction (it works outside every agency): the Records role
        // narrowed to hold no restricted access, held by an Admin user, would give them restricted access back by its default.
        var agency = await AgencyAsync("Super Reset Separation Police");
        await GrantAsync(agency, RoleNames.Records, RolePermissions.For(RoleNames.Records).Where(p => !RolePermissions.RestrictedAccess.Contains(p)));
        using (var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency)))
            Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, SeparationModes.Enforce)).StatusCode);
        var both = await host.CreateUserAsync(RoleNames.Admin, agency);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(both.UserId.ToString()))!, RoleNames.Records)).Succeeded);
        }

        using var super = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Super, Guid.Empty));
        var url = $"/api/v1/agencies/{agency}/roles/{RoleNames.Records}/reset";
        Assert.Contains("1 user who holds the Records clerk role", await RefusedAsync(
            await super.PostAsync(url), HttpStatusCode.Forbidden, SeparationOfDutiesRefusedException.Code));

        // Under Warn the reset is made, and the conflict listed.
        using (var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency)))
        {
            Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, SeparationModes.Warn)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await super.PostAsync(url)).StatusCode);
            Assert.Equal(1, (await RuleAsync(admin, SeparationRules.UserAdminRestricted)).GetProperty("usersInConflict").GetInt32());
        }
    }

    [Fact]
    public async Task Another_agencys_pair_is_not_found_by_any_route()
    {
        var north = await AgencyAsync("North Pair Police");
        var south = await AgencyAsync("South Pair Police");
        using var northAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, north));
        var id = (await JsonOfAsync(await northAdmin.PostAsync("/api/v1/permission-conflicts",
            new { first = Permissions.IncidentWrite, second = Permissions.IncidentApprove }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var southAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, south));
        Assert.Equal(HttpStatusCode.NotFound, (await SetModeAsync(southAdmin, id.ToString("D"), SeparationModes.Enforce)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await southAdmin.GetAsync($"/api/v1/separation-rules/{id}/users")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await southAdmin.DeleteAsync($"/api/v1/permission-conflicts/{id}")).StatusCode);
        Assert.DoesNotContain((await JsonOfAsync(await southAdmin.GetAsync("/api/v1/separation-rules"))).GetProperty("rules").EnumerateArray(),
            r => r.GetProperty("id").GetString() == id.ToString("D"));

        // North's pair is as it was.
        Assert.Equal(SeparationModes.Warn, (await RuleAsync(northAdmin, id.ToString("D"))).GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Under_Enforce_a_user_is_neither_given_nor_given_back_restricted_access_the_administrator_does_not_hold()
    {
        var agency = await AgencyAsync("Enforce Users Police");
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency, active: false);
        Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, SeparationModes.Enforce)).StatusCode);

        Assert.Contains("you can't give restricted access you don't hold yourself", await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{officer.UserId}/roles", new { roles = new[] { RoleNames.Officer, RoleNames.Records } }),
            HttpStatusCode.Forbidden, SeparationOfDutiesRefusedException.Code));
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer.UserId));

        // Q3: nor reactivated, which would give back what the clerk's role grants.
        Assert.Contains("you can't reactivate a user whose role Records grants restricted access", await RefusedAsync(
            await admin.PutAsync($"/api/v1/users/{clerk.UserId}", Save(clerk, agency, [RoleNames.Records], isActive: true)),
            HttpStatusCode.Forbidden, SeparationOfDutiesRefusedException.Code));
        Assert.False(await IsActiveAsync(clerk.UserId));
        Assert.DoesNotContain(await host.AuditRowsOfAsync(adminAccount.UserId),
            r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
    }

    /// <summary>Roadmap 1.20 PR 7a (3.3 D18): with no custodian of records an agency can carry out no sealing order, so the role can always be given.</summary>
    [Theory]
    [InlineData(SeparationModes.Enforce)]
    [InlineData(SeparationModes.Warn)]
    [InlineData(SeparationModes.Off)]
    public async Task An_administrator_can_always_make_somebody_the_custodian_of_records_and_that_is_recorded_in_every_mode(string mode)
    {
        var agency = await AgencyAsync($"Custodian {mode} Police");
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency);
        Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, mode)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{clerk.UserId}/roles",
            new { roles = new[] { RoleNames.Records, RoleNames.CustodianOfRecords } })).StatusCode);

        Assert.Equal(new[] { RoleNames.CustodianOfRecords, RoleNames.Records }, (await RolesOfAsync(clerk.UserId)).Order(StringComparer.Ordinal));
        var given = Assert.Single(await host.AuditRowsOfAsync(adminAccount.UserId), r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        Assert.Equal((AuditCategories.Account, "Warning", agency), (given.Category, given.Severity, given.AgencyId!.Value));
        Assert.Contains(clerk.UserId.ToString(), given.Payload);
        Assert.Contains(Permissions.RestrictedSealed, given.Message);
        Assert.Contains(mode, given.Message);

        // Only the role itself: taking over a custodian's account would hand the administrator what it opens.
        if (mode == SeparationModes.Enforce)
            Assert.Contains("grants restricted access", await RefusedAsync(await admin.PostAsync($"/api/v1/users/{clerk.UserId}/password-reset"),
                HttpStatusCode.Forbidden, SeparationOfDutiesRefusedException.Code));
    }

    [Fact]
    public async Task Under_Enforce_the_sign_in_of_a_user_with_restricted_access_the_administrator_lacks_is_not_reset()
    {
        // A reset lets the administrator act as the user, with the access their role grants: D27's Warn mode records it as a
        // grant, so Enforce refuses it, through the user service's own check (1.3 PR 7c). An officer's too, who runs lookups in the state's
        // files (1G.1, D6). An analyst's, whose role grants none, is reset as before.
        var agency = await AgencyAsync("Enforce Resets Police");
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var analyst = await host.CreateUserAsync(RoleNames.Analyst, agency);
        Assert.Equal(HttpStatusCode.OK, (await SetModeAsync(admin, SeparationRules.UserAdminRestricted, SeparationModes.Enforce)).StatusCode);

        foreach (var route in new[] { "password-reset", "mfa-reset" })
            Assert.Contains("you can't reset the sign-in of a user whose role Records grants restricted access", await RefusedAsync(
                await admin.PostAsync($"/api/v1/users/{clerk.UserId}/{route}"), HttpStatusCode.Forbidden, SeparationOfDutiesRefusedException.Code));
        Assert.Contains("grants restricted access", await RefusedAsync(
            await admin.PostAsync($"/api/v1/users/{officer.UserId}/password-reset"), HttpStatusCode.Forbidden, SeparationOfDutiesRefusedException.Code));
        using (var scope = host.Services.CreateScope())
            Assert.Null((await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(clerk.UserId.ToString()))!
                .PasswordChangeRequired);
        Assert.DoesNotContain(await host.AuditRowsOfAsync(adminAccount.UserId),
            r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/users/{analyst.UserId}/password-reset")).StatusCode);
    }

    [Fact]
    public async Task Under_Warn_a_reactivation_that_gives_back_restricted_access_is_recorded_first_under_the_requests_correlation()
    {
        var agency = await AgencyAsync("Reactivate Police");
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency, active: false);

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{clerk.UserId}", Save(clerk, agency, [RoleNames.Records], isActive: true))).StatusCode);

        Assert.True(await IsActiveAsync(clerk.UserId));
        var rows = await host.AuditRowsOfAsync(adminAccount.UserId);
        var warning = Assert.Single(rows, r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        Assert.Equal((AuditCategories.Account, "Warning", "UserReactivated", agency, AuditSources.Api),
            (warning.Category, warning.Severity, warning.EventType, warning.AgencyId!.Value, warning.Source));
        Assert.Contains(clerk.UserId.ToString(), warning.Payload);
        Assert.Contains(Permissions.RestrictedJuvenile, warning.Message);
        Assert.Contains(rows, r => r.Id != warning.Id && r.CorrelationId == warning.CorrelationId && r.RequestName == "UpdateUserAccountCommand");
    }
}

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3R PR 5b against the real host: a role given in one agency for dates (R11), who may give, end, revoke and cancel one
/// (R13, D27, D37 over its days, R10, the separation rules), that it counts at once (R12), who holds a role, and that
/// whoever leaves an agency holds nothing there (R29). What the dates themselves allow is <c>RoleAssignmentTests</c>'.
/// </summary>
public sealed class RoleAssignmentApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly string[] Defaults =
        [RoleNames.Admin, RoleNames.Command, RoleNames.Officer, RoleNames.Supervisor, RoleNames.Records];

    [Fact]
    public async Task The_routes_answer_401_403_antiforgery_400_and_one_404_for_whoever_is_out_of_reach()
    {
        var agency = await AgencyAsync("Gate Assignment Police");
        var other = await AgencyAsync("Far Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        var target = await host.CreateUserAsync(RoleNames.Officer, agency);
        var url = RolesUrl(target);
        var body = Give(RoleNames.Supervisor, today, confirm: true);

        using (var anonymous = host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(url, body)).StatusCode);
        }
        using (var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync(url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/role-assignments/{Guid.NewGuid()}/revoke", Version(1))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.DeleteAsync($"/api/v1/role-assignments/{Guid.NewGuid()}?expectedVersion=1")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"/api/v1/roles/{RoleNames.Officer}/holders")).StatusCode);
        }

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Post, url, body, withToken: false), HttpStatusCode.BadRequest)));

        // Another agency's officer, a jurisdiction admin (Super's to manage) and nobody: one 404.
        var elsewhere = await host.CreateUserAsync(RoleNames.Officer, other);
        var jurisdictionAdmin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(jurisdictionAdmin.UserId, agency);
        foreach (var id in new[] { elsewhere.UserId, jurisdictionAdmin.UserId, Guid.NewGuid() })
        {
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
                await admin.PostAsync($"/api/v1/personnel/{id}/roles", body), HttpStatusCode.NotFound)));
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/personnel/{id}/roles")).StatusCode);
        }

        // Another agency's assignment is not there, by any route, whoever's it is.
        using var otherAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, other));
        var theirs = await GivenAsync(otherAdmin, elsewhere, Give(RoleNames.Supervisor, today, confirm: true));
        foreach (var response in new[]
                 {
                     await admin.PostAsync($"/api/v1/role-assignments/{theirs.Id}/end", new { endsOn = today, expectedVersion = theirs.Version }),
                     await admin.PostAsync($"/api/v1/role-assignments/{theirs.Id}/revoke", Version(theirs.Version)),
                     await admin.DeleteAsync($"/api/v1/role-assignments/{theirs.Id}?expectedVersion={theirs.Version}"),
                     await admin.PostAsync($"/api/v1/role-assignments/{Guid.NewGuid()}/revoke", Version(1)),
                 })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
        Assert.Equal("Current", Assert.Single(await AssignmentsAsync(otherAdmin, elsewhere)).GetProperty("state").GetString());

        // What the body lacks or gets wrong is a 400 that names it.
        Assert.Equal(["Role"], await ErrorsAsync(await admin.PostAsync(url, Give("custom-aaaaaaaaaaaa", today))));
        Assert.Equal(["Role"], await ErrorsAsync(await admin.PostAsync(url, Give(RoleNames.Super, today))));
        Assert.Equal(["StartsOn"], await ErrorsAsync(await admin.PostAsync(url, new { role = RoleNames.Supervisor })));
        Assert.Equal(["EndsOn"], await ErrorsAsync(await admin.PostAsync(url, Give(RoleNames.Supervisor, today, today.AddDays(-1)))));
        Assert.Equal("role-assignment.past-start", await RefusedAsync(
            await admin.PostAsync(url, Give(RoleNames.Supervisor, today.AddDays(-1))), HttpStatusCode.UnprocessableEntity));
        Assert.Empty(await AssignmentsAsync(admin, target));
    }

    [Fact]
    public async Task A_role_of_the_agencys_own_given_for_dates_counts_at_once_in_that_agency_alone_until_it_is_revoked()
    {
        var agency = await AgencyAsync("Open Assignment Police");
        var beside = await AgencyAsync("Beside Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var key = await MakeRoleAsync(admin, "Roles reader", Permissions.AdminRoles, Permissions.ConfigRead);

        var target = await host.CreateUserAsync(RoleNames.Officer, agency);
        await host.AddMembershipAsync(target.UserId, beside);
        using (var before = await host.SignedInAsync(target))
            Assert.Equal(HttpStatusCode.Forbidden, (await before.GetAsync("/api/v1/roles")).StatusCode);
        var stamp = await StampAsync(target);

        var response = await admin.PostAsync(RolesUrl(target), Give(key, today, today.AddDays(30)));
        var created = await JsonOfAsync(response, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(1, created.GetProperty("version").GetInt64());

        // What they hold today changed, so they sign in again (IA-11, the owner's ruling of 9 December, 1.5 question 3).
        var moved = await StampAsync(target);
        Assert.NotEqual(stamp, moved);
        using var session = await host.SignedInAsync(target);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/v1/roles")).StatusCode);
        var me = await JsonOfAsync(await session.GetAsync("/api/v1/auth/me"));
        Assert.Contains("Roles reader", me.GetProperty("roleNames").EnumerateArray().Select(r => r.GetString()));
        using (var scope = host.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>();
            Assert.Contains(key, roles.RolesOf(agency, target.UserId));
            Assert.Equal([RoleNames.Officer], roles.RolesOf(beside, target.UserId));
        }

        // What it reads, to the person's administrator.
        var read = await JsonOfAsync(await admin.GetAsync(RolesUrl(target)));
        Assert.Equal(today.ToString("yyyy-MM-dd"), read.GetProperty("today").GetString());
        Assert.Equal(RoleNames.Officer, Assert.Single(read.GetProperty("standingRoles").EnumerateArray()).GetProperty("role").GetString());
        var assignment = Assert.Single(read.GetProperty("assignments").EnumerateArray());
        Assert.Equal((id, key, "Roles reader", "Current", false), (assignment.GetProperty("id").GetGuid(), assignment.GetProperty("role").GetString()!,
            assignment.GetProperty("displayName").GetString()!, assignment.GetProperty("state").GetString()!, assignment.GetProperty("isInactive").GetBoolean()));
        Assert.NotNull(assignment.GetProperty("assignedBy").GetString());

        // The role cannot be retired while somebody has it.
        Assert.Equal("role-in-use", await RefusedAsync(
            await admin.PostAsync($"/api/v1/roles/{key}/retire", Version(1)), HttpStatusCode.UnprocessableEntity));

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/v1/role-assignments/{id}/revoke", Version(9))).StatusCode);
        Assert.Equal(2, (await JsonOfAsync(await admin.PostAsync($"/api/v1/role-assignments/{id}/revoke", Version(1)))).GetProperty("version").GetInt64());
        // The open session is refused at its next request, as one that lacks the role or, once its stamp is checked, as ended.
        Assert.NotEqual(moved, await StampAsync(target));
        Assert.Contains((await session.GetAsync("/api/v1/roles")).StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
        Assert.Equal("Revoked", Assert.Single(await AssignmentsAsync(admin, target)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/roles/{key}/retire", Version(1))).StatusCode);

        // A retired role is given to nobody.
        Assert.Equal("role-retired", await RefusedAsync(
            await admin.PostAsync(RolesUrl(target), Give(key, today)), HttpStatusCode.UnprocessableEntity));

        // The log says who was given what, for which days, and that it was stopped, in this agency's trail alone.
        var rows = (await host.AuditRowsOfAsync(adminAccount.UserId))
            .Where(r => r.Category == AuditCategories.Account && r.ActionType is AccountActions.RoleGranted or AccountActions.RoleRevoked)
            .OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal([AccountActions.RoleGranted, AccountActions.RoleRevoked], rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal(agency, r.AgencyId));
        Assert.Contains("Roles reader", rows[0].Message);
        Assert.Contains(key, rows[0].Message);
        Assert.Contains($"from {today:yyyy-MM-dd} to {today.AddDays(30):yyyy-MM-dd}", rows[0].Message);
    }

    [Fact]
    public async Task Nobody_changes_their_own_roles_nor_gives_what_they_do_not_hold_on_every_day_it_is_given_for()
    {
        var agency = await AgencyAsync("Acting Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var actingAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        var target = await host.CreateUserAsync(RoleNames.Officer, agency);
        var until = today.AddDays(14);
        var own = await GivenAsync(admin, actingAccount, Give(RoleNames.Admin, today, until, confirm: true));
        using var acting = await host.SignedInAsync(actingAccount);

        // D27: not one of their own, given or taken.
        Assert.Contains("You can't change your own roles", await DetailAsync(
            await acting.PostAsync(RolesUrl(actingAccount), Give(RoleNames.Supervisor, today, until)), HttpStatusCode.Forbidden));
        Assert.Contains("You can't change your own roles", await DetailAsync(
            await acting.PostAsync($"/api/v1/role-assignments/{own.Id}/end", new { endsOn = today, expectedVersion = own.Version }), HttpStatusCode.Forbidden));

        // D37 over the days (R13): for no longer than they hold it themselves.
        foreach (var body in new[] { Give(RoleNames.Admin, today, null, true), Give(RoleNames.Admin, until, until.AddDays(1), true), Give(RoleNames.Admin, until.AddDays(1), until.AddDays(2), true) })
            Assert.Contains("A role you hold until a date can't be given for longer than you hold it.", await DetailAsync(
                await acting.PostAsync(RolesUrl(target), body), HttpStatusCode.Forbidden));
        // Nor as a standing role, which is for good, whatever its permissions.
        Assert.Contains("A role you hold until a date can't be given for longer", await DetailAsync(
            await acting.PutAsync($"/api/v1/users/{target.UserId}/roles", new { roles = new[] { RoleNames.Officer, RoleNames.Admin } }), HttpStatusCode.Forbidden));
        Assert.Empty(await AssignmentsAsync(admin, target));

        var given = await GivenAsync(acting, target, Give(RoleNames.Admin, today, until, confirm: true));
        Assert.Equal(1, given.Version);

        // Nor passed on for good through a role, which keeps what is put into it.
        var made = await acting.PostAsync("/api/v1/roles", new
        {
            name = "Lasting", grants = new[] { new { permission = Permissions.AdminUsers, scope = "agency" } }, confirmRestrictedAccess = true,
        });
        Assert.Contains($"You don't hold: {Permissions.AdminUsers}", await DetailAsync(made, HttpStatusCode.Forbidden));
        using var scope = host.Services.CreateScope();
        Assert.DoesNotContain(scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().ActiveRoles(agency), r => !RoleNames.Agency.Contains(r));
    }

    [Fact]
    public async Task An_administrator_by_dates_takes_over_no_administrators_account_and_helps_everybody_else()
    {
        // Or two weeks would last: a permanent administrator's account, its password and app reset, gives any role for good.
        var agency = await AgencyAsync("Takeover Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var actingAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        await GivenAsync(admin, actingAccount, Give(RoleNames.Admin, today, today.AddDays(14), confirm: true));
        using var acting = await host.SignedInAsync(actingAccount);
        var other = await host.CreateUserAsync(RoleNames.Admin, agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        object Saved(bool isActive, string? email = null) => new
        {
            firstName = "Saved", lastName = "Tester", email = email ?? other.Email, isActive, primaryAgencyId = agency,
            roles = new[] { RoleNames.Admin }, agencyIds = Array.Empty<Guid>(),
        };

        Assert.Equal(UserRoleAssignmentRule.AccountTakeover, await DetailAsync(
            await acting.PostAsync($"/api/v1/users/{other.UserId}/password-reset"), HttpStatusCode.Forbidden));
        Assert.Equal(UserRoleAssignmentRule.AccountTakeover, await DetailAsync(
            await acting.PostAsync($"/api/v1/users/{other.UserId}/mfa-reset"), HttpStatusCode.Forbidden));
        Assert.Equal(UserRoleAssignmentRule.AccountTakeover, await DetailAsync(
            await acting.PutAsync($"/api/v1/users/{other.UserId}", Saved(true, $"mine-{Guid.NewGuid():N}@api-tests.example")), HttpStatusCode.Forbidden));
        // Their account may be stopped, which gives nobody anything, but not given back.
        Assert.Equal(HttpStatusCode.NoContent, (await acting.PutAsync($"/api/v1/users/{other.UserId}", Saved(false))).StatusCode);
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreReactivated, await DetailAsync(
            await acting.PutAsync($"/api/v1/users/{other.UserId}", Saved(true)), HttpStatusCode.Forbidden));

        Assert.Equal(HttpStatusCode.OK, (await acting.PostAsync($"/api/v1/users/{officer.UserId}/password-reset")).StatusCode);

        // Restricted access of their own that ends does not cover somebody's who keeps theirs: the warning is written (D27), since
        // whoever can sign in as a records clerk goes on reading what the clerk reads.
        await GivenAsync(admin, actingAccount, Give(RoleNames.Records, today, today.AddDays(14), confirm: true));
        using var clerkToo = await host.SignedInAsync(actingAccount);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency);
        Assert.Equal(HttpStatusCode.OK, (await clerkToo.PostAsync($"/api/v1/users/{clerk.UserId}/password-reset")).StatusCode);
        var warning = Assert.Single(await host.AuditRowsOfAsync(actingAccount.UserId), r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        Assert.Equal("UserSignInReset", warning.EventType);
        Assert.Contains(Permissions.RestrictedJuvenile, warning.Message);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{other.UserId}", Saved(true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/users/{other.UserId}/password-reset")).StatusCode);
    }

    [Fact]
    public async Task An_administrator_by_dates_makes_no_role_by_way_of_a_configuration_file()
    {
        // R13: a role a file makes keeps what it holds, as one made on the screen does.
        var source = await AgencyAsync("File Source Police");
        var agency = await AgencyAsync("Import Assignment Police");
        using var sourceAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, source));
        await MakeRoleAsync(sourceAdmin, "Role keeper", Permissions.AdminRoles, Permissions.ConfigRead);
        var document = await JsonOfAsync(await sourceAdmin.GetAsync("/api/v1/configuration/export"));

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var actingAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        var today = await host.AgencyTodayAsync(agency);
        await GivenAsync(admin, actingAccount, Give(RoleNames.Admin, today, today.AddDays(14), confirm: true));
        using var acting = await host.SignedInAsync(actingAccount);

        Assert.Equal("Add", (await RowAsync(admin)).GetProperty("kind").GetString());
        var refused = await RowAsync(acting);
        Assert.Equal("Refused", refused.GetProperty("kind").GetString());
        Assert.Contains("or hold only until a date", refused.GetProperty("reason").GetString());

        async Task<JsonElement> RowAsync(ApiClient by) =>
            (await JsonOfAsync(await by.PostAsync("/api/v1/configuration/import/preview", new { document })))
                .GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("section").GetString() == "roles" && r.GetProperty("title").GetString() == "Role keeper");
    }

    [Fact]
    public async Task A_role_is_ended_revoked_or_cancelled_only_by_whoever_holds_what_the_person_holds_there()
    {
        // The owner's ruling of 13 December, about 16:09, Q2 (#706).
        var agency = await AgencyAsync("Holds More Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var userAdmin = await MakeRoleAsync(admin, "User desk", Permissions.AdminUsers, Permissions.ConfigRead);
        var deskAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        await GivenAsync(admin, deskAccount, Give(userAdmin, today, confirm: true));
        using var desk = await host.SignedInAsync(deskAccount);

        var target = await host.CreateUserAsync(RoleNames.Officer, agency);
        var officers = await GivenAsync(desk, target, Give(RoleNames.Officer, today, today.AddDays(5)));
        // D37: nor gives what they never held. The role is named as people know it, and nothing is said of days.
        var approver = await MakeRoleAsync(admin, "Shift approver", Permissions.IncidentRead, Permissions.IncidentApprove);
        var refused = await DetailAsync(await desk.PostAsync(RolesUrl(target), Give(approver, today)), HttpStatusCode.Forbidden);
        Assert.Contains($"The Shift approver role grants permissions you don't hold: {Permissions.IncidentApprove}", refused);
        Assert.DoesNotContain("until a date", refused);
        // From next month the person is an administrator: from now on somebody at the desk takes nothing from them.
        await GivenAsync(admin, target, Give(RoleNames.Admin, today.AddDays(30), confirm: true));

        foreach (var response in new[]
                 {
                     await desk.PostAsync($"/api/v1/role-assignments/{officers.Id}/end", new { endsOn = today, expectedVersion = 1 }),
                     await desk.PostAsync($"/api/v1/role-assignments/{officers.Id}/revoke", Version(1)),
                     await desk.DeleteAsync($"/api/v1/role-assignments/{officers.Id}?expectedVersion=1"),
                 })
            Assert.Contains("grant permissions you don't hold, so you can't end a role of theirs", await DetailAsync(response, HttpStatusCode.Forbidden));
        // Nor acts as them (R13): a role to come counts for that too.
        Assert.Contains("so you can't reset their password", await DetailAsync(
            await desk.PostAsync($"/api/v1/users/{target.UserId}/password-reset"), HttpStatusCode.Forbidden));

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/role-assignments/{officers.Id}/end", new { endsOn = today, expectedVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/role-assignments/{officers.Id}?expectedVersion=2")).StatusCode);
    }

    [Fact]
    public async Task Restricted_access_a_role_opens_is_confirmed_recorded_and_refused_where_the_agency_keeps_it_apart()
    {
        var agency = await AgencyAsync("Confirm Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var target = await host.CreateUserAsync(RoleNames.Officer, agency);

        // R10: what the role opens, asked before anything is written.
        var asked = await Problem.ReadAsync(
            await admin.PostAsync(RolesUrl(target), Give(RoleNames.Records, today, today.AddDays(9))), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("confirmation-required", Problem.Code(asked));
        Assert.Contains(Permissions.RestrictedJuvenile, asked.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.Empty(await AssignmentsAsync(admin, target));
        Assert.DoesNotContain(await host.AuditRowsOfAsync(adminAccount.UserId), r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        // Days that can't be given are said first, not after somebody confirmed.
        Assert.Equal("role-assignment.past-start", await RefusedAsync(
            await admin.PostAsync(RolesUrl(target), Give(RoleNames.Records, today.AddDays(-1))), HttpStatusCode.UnprocessableEntity));

        var given = await GivenAsync(admin, target, Give(RoleNames.Records, today, today.AddDays(9), confirm: true));
        var rows = await host.AuditRowsOfAsync(adminAccount.UserId);
        var warning = Assert.Single(rows, r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        Assert.Contains(Permissions.RestrictedJuvenile, warning.Message);
        Assert.Contains("Confirmed: ", Assert.Single(rows, r => r.ActionType == AccountActions.RoleGranted).Message);
        await admin.PostAsync($"/api/v1/role-assignments/{given.Id}/revoke", Version(given.Version));

        // Kept apart: refused, whatever is confirmed, for days still to come too.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync(
            $"/api/v1/separation-rules/{SeparationRules.UserAdminRestricted}", new { mode = SeparationModes.Enforce })).StatusCode);
        Assert.Equal(SeparationOfDutiesRefusedException.Code, await RefusedAsync(
            await admin.PostAsync(RolesUrl(target), Give(RoleNames.Records, today.AddDays(40), confirm: true)), HttpStatusCode.Forbidden));

        // A pair of the agency's own, met only on days next month, by a role of its own.
        var writer = await MakeRoleAsync(admin, "Approver", Permissions.IncidentRead, Permissions.IncidentApprove);
        await JsonOfAsync(await admin.PostAsync("/api/v1/permission-conflicts",
            new { first = Permissions.IncidentWrite, second = Permissions.IncidentApprove, mode = SeparationModes.Enforce }), HttpStatusCode.Created);
        Assert.Equal(SeparationOfDutiesRefusedException.Code, await RefusedAsync(
            await admin.PostAsync(RolesUrl(target), Give(writer, today.AddDays(40), today.AddDays(50))), HttpStatusCode.Forbidden));
        Assert.Equal("Revoked", Assert.Single(await AssignmentsAsync(admin, target)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Whoever_leaves_an_agency_holds_nothing_there_and_joining_again_gives_nothing_back()
    {
        var agency = await AgencyAsync("Leaving Assignment Police");
        var home = await AgencyAsync("Home Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        await host.AddMembershipAsync(adminAccount.UserId, home);
        using var admin = await host.SignedInAsync(adminAccount);
        var target = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(target.UserId, agency);
        admin.StateAgency(agency);
        await GivenAsync(admin, target, Give(RoleNames.Supervisor, today, confirm: true));
        await GivenAsync(admin, target, Give(RoleNames.Command, today.AddDays(20), confirm: true));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{target.UserId}", Save(target, home, []))).StatusCode);
        Assert.Empty(RolesOf(agency, target));
        Assert.Equal([RoleNames.Officer], RolesOf(home, target));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{target.UserId}", Save(target, home, [agency]))).StatusCode);
        Assert.Equal([RoleNames.Officer], RolesOf(agency, target));
        Assert.Equal(["Cancelled", "Revoked"], (await AssignmentsAsync(admin, target)).Select(a => a.GetProperty("state").GetString()).Order());

        // Deleted: what was given ends with the account, and the log keeps who had it.
        await GivenAsync(admin, target, Give(RoleNames.Supervisor, today, confirm: true));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/users/{target.UserId}")).StatusCode);
        using var scope = host.Services.CreateScope();
        Assert.All(await scope.ServiceProvider.GetRequiredService<IRoleAssignments>().OfUserAsync(agency, target.UserId),
            a => Assert.True(a.RevokedAtUtc is not null || a.CancelledAtUtc is not null));
        // Each row names the role as one revoked by hand does (R24).
        Assert.Equal(["Role Command (\"Command staff\")", "Role Supervisor (\"Patrol supervisor\")", "Role Supervisor (\"Patrol supervisor\")"],
            (await host.AuditRowsOfAsync(adminAccount.UserId))
                .Where(r => r.ActionType == AccountActions.RoleRevoked && r.AgencyId == agency && r.Payload.Contains("AssignmentId"))
                .Select(r => r.Message[..r.Message.IndexOf(" in agency", StringComparison.Ordinal)]).Order());
    }

    [Fact]
    public async Task Nobody_is_taken_out_of_an_agency_by_somebody_who_holds_less_than_they_do_there()
    {
        // The owner's ruling of 13 December, about 16:09, Q1 (#706): their role would end there, as if it were taken away.
        var home = await AgencyAsync("Desk Home Police");
        var other = await AgencyAsync("Desk Other Police");
        var today = await host.AgencyTodayAsync(other);
        using var homeAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, home));
        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, other);
        await host.AddMembershipAsync(adminAccount.UserId, home);
        using var admin = await host.SignedInAsync(adminAccount);
        admin.StateAgency(other);
        var deskAccount = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(deskAccount.UserId, other);
        foreach (var its in new[] { homeAdmin, admin })
            await GivenAsync(its, deskAccount, Give(await MakeRoleAsync(its, "User desk", Permissions.AdminUsers, Permissions.ConfigRead), today, confirm: true));
        using var desk = await host.SignedInAsync(deskAccount);
        desk.StateAgency(home);

        var target = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(target.UserId, other);
        // From next month they supervise the other agency, which the desk's roles don't reach.
        await GivenAsync(admin, target, Give(RoleNames.Supervisor, today.AddDays(30), confirm: true));

        Assert.Equal(UserRoleAssignmentRule.HoldsMoreAgencyTakenAway, await DetailAsync(
            await desk.PutAsync($"/api/v1/users/{target.UserId}", Save(target, home, [])), HttpStatusCode.Forbidden));
        Assert.Equal([RoleNames.Officer], RolesOf(other, target));
        Assert.Equal("Upcoming", Assert.Single(await AssignmentsAsync(admin, target)).GetProperty("state").GetString());

        // Somebody who holds no more there than the desk does may leave it, and an administrator takes anybody out.
        var officer = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(officer.UserId, other);
        Assert.Equal(HttpStatusCode.NoContent, (await desk.PutAsync($"/api/v1/users/{officer.UserId}", Save(officer, home, []))).StatusCode);
        Assert.Empty(RolesOf(other, officer));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{target.UserId}", Save(target, home, []))).StatusCode);
        Assert.Empty(RolesOf(other, target));
    }

    [Fact]
    public async Task An_administrator_by_dates_never_stands_in_for_the_agencys_last_standing_one()
    {
        // The interim rule of 9 December, until PR 5b-2 brings the dates into the last-administrator rule.
        var agency = await AgencyAsync("Last Assignment Police");
        var home = await AgencyAsync("Last Home Police");
        var today = await host.AgencyTodayAsync(agency);
        var lastAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var last = await host.SignedInAsync(lastAccount);
        var datedAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        var given = await GivenAsync(last, datedAccount, Give(RoleNames.Admin, today, today.AddDays(60), confirm: true));
        using var dated = await host.SignedInAsync(datedAccount);

        // The last standing one can't be made anything else, deactivated or deleted, though somebody else is an administrator today.
        foreach (var response in new[]
                 {
                     await dated.PutAsync($"/api/v1/users/{lastAccount.UserId}/roles", new { roles = new[] { RoleNames.Officer } }),
                     await dated.PutAsync($"/api/v1/users/{lastAccount.UserId}", new
                     {
                         firstName = "Saved", lastName = "Tester", email = lastAccount.Email, isActive = false, primaryAgencyId = agency,
                         roles = new[] { RoleNames.Admin }, agencyIds = Array.Empty<Guid>(),
                     }),
                     await dated.DeleteAsync($"/api/v1/users/{lastAccount.UserId}"),
                 })
            Assert.Equal(LastAdministratorRefusedException.Code, await RefusedAsync(response, HttpStatusCode.Conflict));

        // Nor taken out of the agency by somebody who manages both it and their next home.
        await host.AddMembershipAsync(datedAccount.UserId, home);
        await host.AddMembershipAsync(lastAccount.UserId, home);
        using var homeAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, home));
        await GivenAsync(homeAdmin, datedAccount, Give(RoleNames.Admin, await host.AgencyTodayAsync(home), confirm: true));
        using var datedInBoth = await host.SignedInAsync(datedAccount);
        datedInBoth.StateAgency(agency);
        Assert.Equal(LastAdministratorRefusedException.Code, await RefusedAsync(await datedInBoth.PutAsync($"/api/v1/users/{lastAccount.UserId}", new
        {
            firstName = "Saved", lastName = "Tester", email = lastAccount.Email, isActive = true, primaryAgencyId = home,
            roles = new[] { RoleNames.Admin }, agencyIds = Array.Empty<Guid>(),
        }), HttpStatusCode.Conflict));

        // And one by dates can always be taken back at once, which leaves the standing one.
        last.StateAgency(agency);
        Assert.Equal(HttpStatusCode.OK, (await last.PostAsync($"/api/v1/role-assignments/{given.Id}/revoke", Version(given.Version))).StatusCode);
        Assert.Equal([RoleNames.Admin], RolesOf(agency, lastAccount));
    }

    [Fact]
    public async Task A_roles_holders_are_listed_by_how_they_hold_it_on_today_or_a_later_day()
    {
        var agency = await AgencyAsync("Holders Assignment Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var standing = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        var acting = await host.CreateUserAsync(RoleNames.Officer, agency);
        var given = await GivenAsync(admin, acting, Give(RoleNames.Supervisor, today.AddDays(1), today.AddDays(2), confirm: true));
        var url = $"/api/v1/roles/{RoleNames.Supervisor}/holders";

        var now = await JsonOfAsync(await admin.GetAsync(url));
        Assert.Equal(standing.UserId, Assert.Single(now.GetProperty("holders").EnumerateArray()).GetProperty("userId").GetGuid());
        var tomorrow = (await JsonOfAsync(await admin.GetAsync($"{url}?on={today.AddDays(1):yyyy-MM-dd}"))).GetProperty("holders").EnumerateArray().ToList();
        Assert.Equal(2, tomorrow.Count);
        var dated = Assert.Single(tomorrow, h => h.GetProperty("assignmentId").ValueKind != JsonValueKind.Null);
        Assert.Equal((acting.UserId, given.Id, today.AddDays(2).ToString("yyyy-MM-dd")),
            (dated.GetProperty("userId").GetGuid(), dated.GetProperty("assignmentId").GetGuid(), dated.GetProperty("endsOn").GetString()));
        Assert.DoesNotContain("@", (await JsonOfAsync(await admin.GetAsync(url))).GetRawText());

        Assert.Equal(["On"], await ErrorsAsync(await admin.GetAsync($"{url}?on={today.AddDays(-1):yyyy-MM-dd}")));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/v1/roles/custom-aaaaaaaaaaaa/holders")).StatusCode);
    }

    // ---- Set-up ----

    private static string RolesUrl(TestAccount account) => $"/api/v1/personnel/{account.UserId}/roles";

    private static object Give(string role, DateOnly from, DateOnly? to = null, bool confirm = false) =>
        new { role, startsOn = from, endsOn = to, confirmRestrictedAccess = confirm };

    private static object Version(long expectedVersion) => new { expectedVersion };

    private static object Save(TestAccount user, Guid primary, Guid[] agencies) => new
    {
        firstName = "Saved", lastName = "Tester", email = user.Email, isActive = true, primaryAgencyId = primary,
        roles = new[] { RoleNames.Officer }, agencyIds = agencies,
    };

    private async Task<Guid> AgencyAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[..3].ToUpperInvariant());
        foreach (var role in Defaults)
            await host.SetAgencyRolePermissionsAsync(agency, role, RolePermissions.For(role).Where(p => !Permissions.IsJurisdictionLevel(p)).ToArray());
        return agency;
    }

    private static async Task<string> MakeRoleAsync(ApiClient admin, string name, params string[] permissions) =>
        (await JsonOfAsync(await admin.PostAsync("/api/v1/roles", new
        {
            name, grants = permissions.Select(p => new { permission = p, scope = "agency" }), confirmRestrictedAccess = true,
        }), HttpStatusCode.Created)).GetProperty("role").GetString()!;

    private static async Task<(Guid Id, long Version)> GivenAsync(ApiClient admin, TestAccount to, object body)
    {
        var given = await JsonOfAsync(await admin.PostAsync(RolesUrl(to), body), HttpStatusCode.Created);
        return (given.GetProperty("id").GetGuid(), given.GetProperty("version").GetInt64());
    }

    private static async Task<List<JsonElement>> AssignmentsAsync(ApiClient admin, TestAccount of) =>
        [.. (await JsonOfAsync(await admin.GetAsync(RolesUrl(of)))).GetProperty("assignments").EnumerateArray()];

    private async Task<string> StampAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(account.UserId.ToString()))!.SecurityStamp!;
    }

    private IReadOnlyList<string> RolesOf(Guid agency, TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUserAgencyRoles>().RolesOf(agency, account.UserId);
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string?> RefusedAsync(HttpResponseMessage response, HttpStatusCode status) =>
        Problem.Code(await Problem.ReadAsync(response, status));

    private static async Task<string> DetailAsync(HttpResponseMessage response, HttpStatusCode status) =>
        (await Problem.ReadAsync(response, status)).GetProperty("detail").GetString()!;

    private static async Task<string[]> ErrorsAsync(HttpResponseMessage response) =>
        [.. (await Problem.ReadAsync(response, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name)];
}

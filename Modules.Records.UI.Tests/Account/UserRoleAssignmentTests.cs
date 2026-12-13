using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.3, D27 and D37 for the Users page: nobody changes their own roles, and nobody gives a user a role whose
/// permissions they do not hold, in each agency the user belongs to. Roles are global to the user while what a role
/// grants is each agency's, so agency A's administrator cannot make a user who also belongs to agency B an Admin in B.
/// Taking a role away is allowed. Enforced by <see cref="UserManagementService"/>, for the page and for the requests of classic
/// B1a alike (<c>UserAdministrationApiTests</c> runs each case once through <c>/api/v1/users</c>).
/// </summary>
public sealed class UserRoleAssignmentTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    private readonly AgencyRoleGrants _grants = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly IdentityTestHost _host;

    public UserRoleAssignmentTests()
    {
        _host = new IdentityTestHost(configure: services =>
        {
            services.AddSingleton<IAgencyRolePermissions>(_grants);
            services.AddSingleton<IAuditWriter>(_audit);
        });
    }

    [Fact]
    public async Task Nobody_changes_their_own_roles_but_may_edit_the_rest_of_their_account()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);

        var refused = await UpdateAsync(admin, admin, [RoleNames.Admin, RoleNames.Supervisor]);
        Assert.Contains(refused.Errors, e => e.Code == UserRoleAssignmentRule.OwnRolesCode);
        refused = await UpdateAsync(admin, admin, [RoleNames.Officer]);
        Assert.Contains(refused.Errors, e => e.Code == UserRoleAssignmentRule.OwnRolesCode);
        Assert.Equal([RoleNames.Admin], await RolesOfAsync(admin));

        // The same roles, with a new name, is not a change of roles.
        Assert.True((await UpdateAsync(admin, admin, [RoleNames.Admin], firstName: "Renamed")).Succeeded);
    }

    [Fact]
    public async Task A_role_granting_a_permission_the_assigner_lacks_in_the_agency_is_refused()
    {
        // Agency A took audit.read from its administrators; the Command role still grants it there.
        _grants.Set(AgencyA, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);

        var refused = await UpdateAsync(admin, officer, [RoleNames.Officer, RoleNames.Command]);

        var error = Assert.Single(refused.Errors);
        Assert.Equal(UserRoleAssignmentRule.RoleNotHeldCode, error.Code);
        Assert.Contains("The Command role grants permissions you don't hold: audit.read.", error.Description);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer));

        // Nor on a new user.
        var (created, _) = await Service(admin).CreateAsync("New", "User", "new@a.test", IdentityTestHost.Password,
            JurisdictionId, AgencyA, [RoleNames.Command], [AgencyA]);
        Assert.Contains(created.Errors, e => e.Code == UserRoleAssignmentRule.RoleNotHeldCode);
        using var scope = _host.Provider.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync("new@a.test"));
    }

    [Fact]
    public async Task A_role_for_a_user_who_also_belongs_to_an_agency_the_assigner_is_not_in_is_refused()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var shared = await UserAsync("shared@a.test", [RoleNames.Officer], AgencyA, AgencyB);

        var refused = await UpdateAsync(admin, shared, [RoleNames.Officer, RoleNames.Admin], agencies: [AgencyA]);

        var error = Assert.Single(refused.Errors);
        Assert.Equal(UserRoleAssignmentRule.RoleNotHeldCode, error.Code);
        Assert.Contains("an agency you are not in", error.Description);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(shared));
    }

    [Fact]
    public async Task A_role_whose_permissions_the_assigner_holds_in_each_of_the_users_agencies_is_given()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA, AgencyB);
        var shared = await UserAsync("shared@a.test", [RoleNames.Officer], AgencyA, AgencyB);

        var result = await UpdateAsync(admin, shared, [RoleNames.Officer, RoleNames.Supervisor], agencies: [AgencyA, AgencyB]);

        Assert.True(result.Succeeded, string.Join(" ", result.Errors.Select(e => e.Description)));
        Assert.Equal(new[] { RoleNames.Officer, RoleNames.Supervisor }.Order(StringComparer.Ordinal), (await RolesOfAsync(shared)).Order(StringComparer.Ordinal));

        // But not the platform administrator's role, which is not an agency role and is never given here.
        var super = await UpdateAsync(admin, shared, [RoleNames.Officer, RoleNames.Supervisor, RoleNames.Super], agencies: [AgencyA, AgencyB]);
        Assert.Contains(super.Errors, e => e.Code == UserRoleAssignmentRule.UnknownRoleCode);
    }

    [Fact]
    public async Task Adding_an_agency_gives_the_users_roles_there_and_is_held_to_the_same_rule()
    {
        // Agency B's administrators do not hold audit.read; the analyst's role there still grants it.
        _grants.Set(AgencyB, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        var admin = await UserAsync("admin@ab.test", [RoleNames.Admin], AgencyA, AgencyB);
        var commander = await UserAsync("command@a.test", [RoleNames.Command], AgencyA);

        var refused = await UpdateAsync(admin, commander, [RoleNames.Command], agencies: [AgencyA, AgencyB]);

        Assert.Contains(refused.Errors, e => e.Code == UserRoleAssignmentRule.RoleNotHeldCode);
        Assert.Equal([AgencyA], await AgenciesOfAsync(commander));
    }

    [Fact]
    public async Task A_role_that_reads_wider_than_the_assigner_is_refused()
    {
        // Roadmap 1.3, PR 5 (D37 for user roles): agency A's administrators read incidents at own scope only, so they may not
        // give a role that reads them agency-wide, nor reset the sign-in of someone who holds one.
        _grants.Narrow(AgencyA, RoleNames.Admin, Permissions.IncidentRead, PermissionScope.Own);
        var admin = await UserAsync("admin@own.test", [RoleNames.Admin], AgencyA);
        var officer = await UserAsync("officer@own.test", [RoleNames.Dispatcher], AgencyA);

        var refused = await UpdateAsync(admin, officer, [RoleNames.Officer], agencies: [AgencyA]);

        var error = Assert.Single(refused.Errors);
        Assert.Equal(UserRoleAssignmentRule.RoleNotHeldCode, error.Code);
        Assert.Contains("incident.read at agency scope (you hold it at own)", error.Description);
        Assert.Equal([RoleNames.Dispatcher], await RolesOfAsync(officer));
        Assert.True(UserRoleAssignmentRule.RefusesAccountTakeover(_grants, r => r == RoleNames.Admin, new HashSet<Guid> { AgencyA },
            [RoleNames.Officer], [AgencyA]));

        // A role that reads them no wider than the administrator does is given.
        _grants.Narrow(AgencyA, RoleNames.Officer, Permissions.IncidentRead, PermissionScope.Own);
        Assert.True((await UpdateAsync(admin, officer, [RoleNames.Officer], agencies: [AgencyA])).Succeeded);
    }

    [Fact]
    public async Task Taking_a_role_away_is_allowed_whatever_the_assigner_holds_or_the_user_belongs_to()
    {
        _grants.Set(AgencyA, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var shared = await UserAsync("shared@a.test", [RoleNames.Officer, RoleNames.Command], AgencyA, AgencyB);

        var result = await UpdateAsync(admin, shared, [RoleNames.Officer], agencies: [AgencyA]);

        Assert.True(result.Succeeded, string.Join(" ", result.Errors.Select(e => e.Description)));
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(shared));
        Assert.Equal(new[] { AgencyA, AgencyB }.Order(), (await AgenciesOfAsync(shared)).Order()); // agency B's assignment is kept
    }

    // ---- helpers ----

    [Fact]
    public async Task Resetting_the_sign_in_of_a_user_whose_roles_grant_more_than_the_caller_holds_is_refused()
    {
        // D37: a password or authenticator reset, or a new email for the reset to go to, lets the caller act as the user.
        _grants.Set(AgencyA, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var commander = await UserAsync("command@a.test", [RoleNames.Command], AgencyA);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);

        var password = (await Service(admin).ResetPasswordAsync(commander.Id)).Result;
        Assert.Contains(password.Errors, e => e.Code == UserRoleAssignmentRule.AccountTakeoverCode);
        var mfa = await Service(admin).ResetMfaAsync(commander.Id);
        Assert.Contains(mfa.Errors, e => e.Code == UserRoleAssignmentRule.AccountTakeoverCode);
        var email = await Service(admin).UpdateAsync(commander.Id, commander.FirstName, commander.LastName, "mine@a.test",
            isActive: true, commander.AgencyId, [RoleNames.Command], [AgencyA]);
        Assert.Contains(email.Errors, e => e.Code == UserRoleAssignmentRule.AccountTakeoverCode);
        using (var scope = _host.Provider.CreateScope())
            Assert.Equal("command@a.test", (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(commander.Id))!.Email);

        // A user whose roles grant nothing the caller lacks can still be helped.
        Assert.True((await Service(admin).ResetPasswordAsync(officer.Id)).Result.Succeeded);
        Assert.True((await Service(admin).ResetMfaAsync(officer.Id)).Succeeded);
    }

    [Fact]
    public async Task A_demo_accounts_password_is_not_reset_while_the_demo_is_on()
    {
        // Issue #91 and roadmap 1.5 D16: its password is public or it has none, a new one signs every visitor out, and the
        // account could never clear the temporary password's reason, since its own change is refused too.
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var visitor = await UserAsync("visitor-1@a.test", [RoleNames.Officer], AgencyA);
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddClaimAsync((await users.FindByIdAsync(visitor.Id))!, new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));
        }

        var reset = await Service(admin).ResetPasswordAsync(visitor.Id);

        Assert.Contains(reset.Result.Errors, e => e.Code == "DemoAccount");
        Assert.Null(reset.TemporaryPassword);
        using (var scope = _host.Provider.CreateScope())
            Assert.Null((await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(visitor.Id))!.PasswordChangeRequired);
    }

    [Fact]
    public async Task Resetting_the_sign_in_of_a_user_who_holds_restricted_access_the_caller_lacks_is_recorded_as_giving_it_is()
    {
        // Roadmap 1.3, D27 with D16: a supervisor sees juvenile records and the administrator does not. The takeover rule
        // leaves restricted access out, so the administrator can still reset the supervisor's password; but the reset
        // lets them sign in as the supervisor, so under D27's Warn mode it is recorded, and not made when it cannot be.
        Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Supervisor));
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Admin));
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var supervisor = await UserAsync("sergeant@a.test", [RoleNames.Supervisor], AgencyA);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);

        var reset = (await Service(admin).ResetPasswordAsync(supervisor.Id)).Result;

        Assert.True(reset.Succeeded, string.Join(" ", reset.Errors.Select(e => e.Description)));
        var row = Assert.Single(_audit.Entries);
        Assert.Equal((AuditCategories.Account, UserRoleAssignmentRule.RestrictedAccessGivenAction, "Warning", AgencyA),
            (row.Category, row.ActionType, row.Severity, row.AgencyId!.Value));
        Assert.Equal("UserSignInReset", row.EventType);
        Assert.Equal(Guid.Parse(admin.Id), row.UserId);
        Assert.Contains(supervisor.Id, row.Payload);
        Assert.Contains(Permissions.RestrictedJuvenile, row.Message);
        Assert.StartsWith("Sign-in reset", row.Message);

        // The authenticator reset is recorded the same way.
        _audit.Entries.Clear();
        Assert.True((await Service(admin).ResetMfaAsync(supervisor.Id)).Succeeded);
        Assert.Equal("UserSignInReset", Assert.Single(_audit.Entries).EventType);

        // A reset the audit trail cannot record is not made (fail closed).
        _audit.Entries.Clear();
        _audit.Fail = true;
        var unrecorded = (await Service(admin).ResetPasswordAsync(supervisor.Id)).Result;
        Assert.Contains(unrecorded.Errors, e => e.Code == UserRoleAssignmentRule.AuditUnavailableCode);
        _audit.Fail = false;

        // A user who holds no restricted access is reset with no such row, and so is one's own account.
        Assert.True((await Service(admin).ResetPasswordAsync(officer.Id)).Result.Succeeded);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Only_the_agency_roles_spelled_exactly_can_be_given()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);

        foreach (var name in new[] { "admin", "ADMIN", RoleNames.Super, "Reserve officer" })
        {
            var refused = await UpdateAsync(admin, officer, [RoleNames.Officer, name]);
            Assert.Contains(refused.Errors, e => e.Code == UserRoleAssignmentRule.UnknownRoleCode);
        }
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer));
    }

    [Fact]
    public async Task An_administrator_whose_roles_were_taken_away_cannot_go_on_giving_them_from_an_open_session()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);
        var openTab = Service(admin); // signed in, and still holding Admin in that session

        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var stored = (await users.FindByIdAsync(admin.Id))!;
            await users.RemoveFromRoleAsync(stored, RoleNames.Admin);
            await users.AddToRoleAsync(stored, RoleNames.Officer);
        }

        var refused = await openTab.UpdateAsync(officer.Id, officer.FirstName, officer.LastName, officer.Email!, isActive: true,
            officer.AgencyId, [RoleNames.Officer, RoleNames.Supervisor], [AgencyA]);
        Assert.Contains(refused.Errors, e => e.Code == UserRoleAssignmentRule.RoleNotHeldCode);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer));
    }

    [Fact]
    public async Task A_change_of_roles_or_agencies_ends_the_users_open_sessions()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA, AgencyB);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);
        var before = await StampOfAsync(officer);

        Assert.True((await UpdateAsync(admin, officer, [RoleNames.Officer], firstName: "Renamed")).Succeeded);
        Assert.Equal(before, await StampOfAsync(officer)); // a rename changes no access

        Assert.True((await UpdateAsync(admin, officer, [RoleNames.Officer, RoleNames.Supervisor])).Succeeded);
        var afterRole = await StampOfAsync(officer);
        Assert.NotEqual(before, afterRole);

        Assert.True((await UpdateAsync(admin, officer, [RoleNames.Officer, RoleNames.Supervisor], [AgencyA, AgencyB])).Succeeded);
        Assert.NotEqual(afterRole, await StampOfAsync(officer));
    }

    private async Task<string?> StampOfAsync(ApplicationUser user)
    {
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetSecurityStampAsync((await users.FindByIdAsync(user.Id))!);
    }

    [Fact]
    public async Task The_restricted_access_warning_is_joined_to_the_administration_call_that_gave_it()
    {
        // Roadmap 1.4, PR 4b part 2: the administration proxy sets the call's caller around it (AccountAuditContext);
        // the warning row takes the call's correlation id, as its Account rows do, so the two read together.
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var clerk = await UserAsync("clerk@a.test", [RoleNames.Officer], AgencyA);
        var call = Guid.NewGuid();

        IdentityResult given;
        using (AccountAuditContext.Begin(new AccountAuditContext.Caller(
                   (Guid.NewGuid(), AgencyA, Guid.Parse(admin.Id)), WebOrigin.Source, WebOrigin.ClientAddress, WebOrigin.SessionId, call)))
            given = await UpdateAsync(admin, clerk, [RoleNames.Records]);

        Assert.True(given.Succeeded, string.Join(" ", given.Errors.Select(e => e.Description)));
        var row = Assert.Single(_audit.Entries);
        Assert.Equal(UserRoleAssignmentRule.RestrictedAccessGivenAction, row.ActionType);
        Assert.Equal(call, row.CorrelationId);
    }

    [Fact]
    public async Task An_administrator_gives_a_role_that_opens_restricted_access_they_do_not_hold_under_Ds27_default()
    {
        // Records holds protection-order.confidential, which Admin never does by default (restricted access, D27): user
        // administration and restricted access are separate duties, so under D27's default mode (Warn) the grant stands.
        Assert.Contains(Permissions.ProtectionOrderConfidential, RolePermissions.For(RoleNames.Records));
        Assert.DoesNotContain(Permissions.ProtectionOrderConfidential, RolePermissions.For(RoleNames.Admin));
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var clerk = await UserAsync("clerk@a.test", [RoleNames.Officer], AgencyA);

        var given = await UpdateAsync(admin, clerk, [RoleNames.Records]);

        Assert.True(given.Succeeded, string.Join(" ", given.Errors.Select(e => e.Description)));
        Assert.Equal([RoleNames.Records], await RolesOfAsync(clerk));

        // The access audit is the control in Warn mode: a warning row naming who gave which role, to whom, and what.
        var row = Assert.Single(_audit.Entries);
        Assert.Equal((AuditCategories.Account, UserRoleAssignmentRule.RestrictedAccessGivenAction, "Warning", AgencyA),
            (row.Category, row.ActionType, row.Severity, row.AgencyId!.Value));
        Assert.Equal(Guid.Parse(admin.Id), row.UserId);
        // Where the administrator was: the caller's own origin, not System from a scope that knows no request (AU-3).
        Assert.Equal((WebOrigin.Source, WebOrigin.ClientAddress, WebOrigin.SessionId), (row.Source, row.ClientAddress, row.SessionId));
        Assert.Contains(clerk.Id, row.Payload);
        Assert.Contains(Permissions.ProtectionOrderConfidential, row.Message);
        Assert.Contains(RoleNames.Records, row.Message);

        // A grant the audit trail cannot record is not made (fail closed).
        var second = await UserAsync("clerk2@a.test", [RoleNames.Officer], AgencyA);
        _audit.Fail = true;
        var unrecorded = await UpdateAsync(admin, second, [RoleNames.Records]);
        Assert.Contains(unrecorded.Errors, e => e.Code == UserRoleAssignmentRule.AuditUnavailableCode);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(second));
        _audit.Fail = false;

        // A grant of roles whose permissions the administrator holds writes no such row.
        _audit.Entries.Clear();
        Assert.True((await UpdateAsync(admin, second, [RoleNames.Officer, RoleNames.Investigator])).Succeeded);
        Assert.Empty(_audit.Entries);

        // Supervisor sees juvenile and sensitive records (roadmap 1.3, D16), which Admin does not by default: giving it
        // is giving restricted access, so it is recorded the same way.
        Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Supervisor));
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Admin));
        Assert.True((await UpdateAsync(admin, second, [RoleNames.Officer, RoleNames.Supervisor])).Succeeded);
        var supervisorRow = Assert.Single(_audit.Entries);
        Assert.Equal(UserRoleAssignmentRule.RestrictedAccessGivenAction, supervisorRow.ActionType);
        Assert.Contains(Permissions.RestrictedJuvenile, supervisorRow.Message);

        // Still never to themselves (D27), whatever the role opens.
        Assert.Contains((await UpdateAsync(admin, admin, [RoleNames.Admin, RoleNames.Records])).Errors,
            e => e.Code == UserRoleAssignmentRule.OwnRolesCode);
    }

    [Fact]
    public async Task A_user_with_no_home_agency_is_managed_by_Super_users_only()
    {
        // A jurisdiction admin (1.26) belongs to each agency they set up, so that agency's first Admin shares an agency
        // with them, and holds the only role they hold: without this rule, the Admin could take the account over.
        var jurisdictionAdmin = await HomelessUserAsync("jurisdiction@a.test", RoleNames.Admin, AgencyA);
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);

        static void Refused(IdentityResult result) =>
            Assert.Contains(result.Errors, e => e.Code == UserRoleAssignmentRule.ManagedBySuperOnlyCode);
        Refused((await Service(admin).ResetPasswordAsync(jurisdictionAdmin.Id)).Result);
        Refused(await Service(admin).ResetMfaAsync(jurisdictionAdmin.Id));
        Refused(await Service(admin).UnlockAsync(jurisdictionAdmin.Id));
        Refused(await Service(admin).UpdateAsync(jurisdictionAdmin.Id, "Renamed", jurisdictionAdmin.LastName, jurisdictionAdmin.Email!,
            isActive: true, Guid.Empty, [RoleNames.Admin], [AgencyA]));
        Refused(await Service(admin).DeleteAsync(jurisdictionAdmin.Id));
        using (var scope = _host.Provider.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(jurisdictionAdmin.Id);
            Assert.NotNull(stored);
            Assert.Equal("Test", stored.FirstName);
        }

        // Super, outside every agency, still manages them.
        var super = await HomelessUserAsync("super@a.test", RoleNames.Super);
        Assert.True((await Service(super).ResetPasswordAsync(jurisdictionAdmin.Id)).Result.Succeeded);
    }

    [Fact]
    public async Task A_user_with_no_home_agency_and_no_role_cannot_be_made_a_jurisdiction_admin_by_an_agency_admin()
    {
        // The rule keys on the missing home agency, not on the roles held. A user with no home agency who holds no role
        // passes the takeover check (there is nothing to give), and an agency Admin holds every permission Admin grants
        // in the agency, so without it the Admin could give them Admin, which with no home agency is a jurisdiction
        // admin (1.26), able to set up agencies.
        var pending = await HomelessUserAsync("pending@a.test", role: null, AgencyA);
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);

        var result = await Service(admin).UpdateAsync(pending.Id, pending.FirstName, pending.LastName, pending.Email!,
            isActive: true, Guid.Empty, [RoleNames.Admin], [AgencyA]);
        Assert.Contains(result.Errors, e => e.Code == UserRoleAssignmentRule.ManagedBySuperOnlyCode);
        Assert.Contains((await Service(admin).ResetPasswordAsync(pending.Id)).Result.Errors,
            e => e.Code == UserRoleAssignmentRule.ManagedBySuperOnlyCode);
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.Empty(await users.GetRolesAsync((await users.FindByIdAsync(pending.Id))!));
        }

        // Super gives the role.
        var super = await HomelessUserAsync("super@a.test", RoleNames.Super);
        Assert.True((await Service(super).UpdateAsync(pending.Id, pending.FirstName, pending.LastName, pending.Email!,
            isActive: true, Guid.Empty, [RoleNames.Admin], [AgencyA])).Succeeded);
    }

    /// <summary>A user with no home agency (<c>AgencyId</c> empty), a member of <paramref name="memberOf"/>, holding
    /// <paramref name="role"/> when one is given.</summary>
    private async Task<ApplicationUser> HomelessUserAsync(string email, string? role, params Guid[] memberOf)
    {
        using var scope = _host.Provider.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var name in RoleNames.All)
            if (!await roleManager.RoleExistsAsync(name))
                await roleManager.CreateAsync(new IdentityRole(name));

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email, Email = email, EmailConfirmed = true, FirstName = "Test", LastName = "User", IsActive = true,
            JurisdictionId = JurisdictionId, AgencyId = Guid.Empty,
        };
        Assert.True((await users.CreateAsync(user, IdentityTestHost.Password)).Succeeded);
        if (role is not null)
            await users.AddToRoleAsync(user, role);

        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        auth.UserAgencies.AddRange(memberOf.Select(a => ApplicationUserAgency.Create(user.Id, a)));
        await auth.SaveChangesAsync();
        return user;
    }

    private async Task<ApplicationUser> UserAsync(string email, string[] roles, Guid primaryAgency, params Guid[] otherAgencies)
    {
        using var scope = _host.Provider.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in RoleNames.All)
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email, Email = email, EmailConfirmed = true, FirstName = "Test", LastName = "User", IsActive = true,
            JurisdictionId = JurisdictionId, AgencyId = primaryAgency,
        };
        Assert.True((await users.CreateAsync(user, IdentityTestHost.Password)).Succeeded);
        await users.AddToRolesAsync(user, roles);

        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        auth.UserAgencies.AddRange(new[] { primaryAgency }.Concat(otherAgencies).Distinct().Select(a => ApplicationUserAgency.Create(user.Id, a)));
        await auth.SaveChangesAsync();
        return user;
    }

    private Task<IdentityResult> UpdateAsync(
        ApplicationUser caller, ApplicationUser target, string[] roles, Guid[]? agencies = null, string? firstName = null)
        => Service(caller).UpdateAsync(target.Id, firstName ?? target.FirstName, target.LastName, target.Email!, isActive: true,
            target.AgencyId, roles, agencies ?? [target.AgencyId]);

    private async Task<List<string>> RolesOfAsync(ApplicationUser user)
    {
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GetRolesAsync((await users.FindByIdAsync(user.Id))!)).ToList();
    }

    private async Task<List<Guid>> AgenciesOfAsync(ApplicationUser user)
    {
        using var scope = _host.Provider.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return auth.UserAgencies.Where(ua => ua.UserId == user.Id).Select(ua => ua.AgencyId).ToList();
    }

    /// <summary>The service as <paramref name="caller"/>, signed in with their roles.</summary>
    private UserManagementService Service(ApplicationUser caller)
    {
        var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = users.GetRolesAsync(users.FindByIdAsync(caller.Id).GetAwaiter().GetResult()!).GetAwaiter().GetResult();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, caller.Id), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));
        return new UserManagementService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            _host.Configuration,
            new UserAdministrationCaller(new FixedAuthState(principal), new Microsoft.AspNetCore.Http.HttpContextAccessor(),
                scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>()),
            WebOrigin,
            NullLogger<UserManagementService>.Instance);
    }

    public void Dispose() => _host.Dispose();

    /// <summary>The administrator's circuit, as <c>UiAuditOrigin</c> reports it.</summary>
    private static readonly FixedAuditOrigin WebOrigin = new(AuditSources.Web, "203.0.113.7", "session-of-the-admin");

    private sealed record FixedAuditOrigin(string Source, string? ClientAddress, string? SessionId) : IAuditOrigin;

    private sealed class CapturingAuditWriter : IAuditWriter
    {
        public List<AuditAccessEntry> Entries { get; } = [];
        public bool Fail { get; set; }

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            if (Fail)
                throw new InvalidOperationException("The audit store is unavailable.");
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedAuthState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }

    /// <summary>Each agency's roles: the defaults, except where a test changed one, as an agency's Roles page does.</summary>
    private sealed class AgencyRoleGrants : IAgencyRolePermissions
    {
        private readonly Dictionary<(Guid, string), IReadOnlySet<string>> _changed = [];
        private readonly Dictionary<(Guid, string), IReadOnlyDictionary<string, PermissionScope>> _scopes = [];

        public void Set(Guid agencyId, string role, IEnumerable<string> permissions) =>
            _changed[(agencyId, role)] = permissions.ToHashSet(StringComparer.Ordinal);

        /// <summary>Holds <paramref name="permission"/> in <paramref name="role"/> at <paramref name="scope"/> (roadmap 1.3, PR 5).</summary>
        public void Narrow(Guid agencyId, string role, string permission, PermissionScope scope) =>
            _scopes[(agencyId, role)] = new Dictionary<string, PermissionScope>(
                _scopes.TryGetValue((agencyId, role), out var held) ? held : new Dictionary<string, PermissionScope>()) { [permission] = scope };

        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            _changed.TryGetValue((agencyId, role), out var held) ? held : RolePermissions.For(role);

        public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role) =>
            For(agencyId, role).ToDictionary(p => p,
                p => _scopes.TryGetValue((agencyId, role), out var narrower) && narrower.TryGetValue(p, out var scope) ? scope : PermissionScope.Agency,
                StringComparer.Ordinal);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            RoleNames.All.Any(role => isInRole(role) && For(agencyId, role).Contains(permission));

        public void Invalidate(Guid agencyId) { }
    }
}

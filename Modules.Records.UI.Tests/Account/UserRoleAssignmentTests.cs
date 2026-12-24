using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.3, D27 and D37 in the user service (<see cref="UserManagementService"/>), what stays there since 1.3 PR 7b moved
/// role changes to the role writer: nobody changes their own roles; an agency added to a user is a grant of their roles there;
/// resetting a user's sign-in is held to the account-takeover rule, with the restricted-access warning; Super-only users; and
/// an agency administrator's role change is refused here. The role cases themselves (D37 per agency, the reach of Q1, wider
/// scopes, taking a role away, stale sessions, the warning row of a role given, the last administrator) moved to the command:
/// <c>UserRolesRequestTests</c> and, against the real host, <c>UserAdministrationApiTests</c> and <c>UserRolesApiTests</c>.
/// </summary>
public sealed class UserRoleAssignmentTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    private readonly AgencyRoleGrants _grants = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly IdentityTestHost _host;

    /// <summary>Each agency's <c>user-admin-restricted</c> mode (Warn unless a test sets one), which the real checks read.</summary>
    private readonly Dictionary<Guid, string> _restrictedModes = [];

    /// <summary>Whether another instance keeps every turn to change who holds what, longer than one is waited for.</summary>
    private bool _turnTakenElsewhere;

    public UserRoleAssignmentTests()
    {
        _host = new IdentityTestHost(configure: services =>
        {
            services.AddSingleton<IAgencyRolePermissions>(_grants);
            services.AddSingleton<IAuditWriter>(_audit);
            services.AddScoped<IUserRoleStore, UserRoleStore>();
            services.AddScoped<IAgencyDirectory, AgencyDirectory>();
            // The separation checks of roadmap 1.3 PR 7c, over the modes a test sets (no records database here).
            services.AddScoped<ISeparationOfDuties>(sp => new SeparationOfDuties(_grants, sp.GetRequiredService<IUserRoleStore>(), new AgencyDays(),
                (agency, _) => Task.FromResult(new AgencySeparation(agency,
                    [SeparationRules.UserAdminRestrictedIn(_restrictedModes.GetValueOrDefault(agency, SeparationModes.Warn))]))));
            // The last-administrator rule (1.3R, R14), whose turns this process has to itself on SQLite.
            services.AddSingleton<IUserOrganization>(new AgencyDays());
            services.AddScoped<IAccessChangeLock>(sp => _turnTakenElsewhere
                ? new KeptElsewhere()
                : new AccessChangeLock(sp.GetRequiredService<IServiceScopeFactory>()));
            services.AddTransient<LastAdministratorRule>();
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
    public async Task Under_Enforce_an_agency_added_to_a_user_whose_role_holds_restricted_access_the_caller_lacks_is_refused()
    {
        // Roadmap 1.3 PR 7c: the agency grant D27's Warn mode records is refused where the agency added enforces
        // user-admin-restricted, before anything is saved; where it warns, it is recorded and made.
        Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Supervisor));
        var admin = await UserAsync("admin@ab.test", [RoleNames.Admin], AgencyA, AgencyB);
        var supervisor = await UserAsync("sergeant@a.test", [RoleNames.Supervisor], AgencyA);
        _restrictedModes[AgencyB] = SeparationModes.Enforce;

        var refused = await UpdateAsync(admin, supervisor, [RoleNames.Supervisor], agencies: [AgencyA, AgencyB]);

        var error = Assert.Single(refused.Errors);
        Assert.Equal(UserRoleAssignmentRule.SeparationOfDutiesCode, error.Code);
        Assert.Contains("you can't give restricted access you don't hold yourself", error.Description);
        Assert.Equal([AgencyA], await AgenciesOfAsync(supervisor));
        Assert.Empty(_audit.Entries);

        _restrictedModes[AgencyB] = SeparationModes.Warn;
        Assert.True((await UpdateAsync(admin, supervisor, [RoleNames.Supervisor], agencies: [AgencyA, AgencyB])).Succeeded);
        Assert.Equal(AgencyB, Assert.Single(_audit.Entries).AgencyId);
    }

    [Fact]
    public async Task Under_Off_a_sign_in_reset_of_a_user_with_restricted_access_writes_no_warning_and_under_Enforce_is_refused()
    {
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var supervisor = await UserAsync("sergeant@a.test", [RoleNames.Supervisor], AgencyA);

        _restrictedModes[AgencyA] = SeparationModes.Off;
        Assert.True((await Service(admin).ResetPasswordAsync(supervisor.Id)).Result.Succeeded);
        Assert.Empty(_audit.Entries);

        _restrictedModes[AgencyA] = SeparationModes.Enforce;
        var refused = (await Service(admin).ResetPasswordAsync(supervisor.Id)).Result;
        Assert.Equal(UserRoleAssignmentRule.SeparationOfDutiesCode, Assert.Single(refused.Errors).Code);
        Assert.Contains(UserRoleAssignmentRule.SeparationOfDutiesCode,
            (await Service(admin).ResetMfaAsync(supervisor.Id)).Errors.Select(e => e.Code));
        Assert.Empty(_audit.Entries);
    }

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
    public async Task A_change_of_agencies_ends_the_users_open_sessions_and_a_rename_does_not()
    {
        // A change of roles ends them too, through the role writer (UserRolesApiTests).
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA, AgencyB);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);
        var before = await StampOfAsync(officer);

        Assert.True((await UpdateAsync(admin, officer, [RoleNames.Officer], firstName: "Renamed")).Succeeded);
        Assert.Equal(before, await StampOfAsync(officer)); // a rename changes no access

        Assert.True((await UpdateAsync(admin, officer, [RoleNames.Officer], [AgencyA, AgencyB])).Succeeded);
        Assert.NotEqual(before, await StampOfAsync(officer));
    }

    [Fact]
    public async Task An_agency_administrators_role_change_is_refused_here_since_roles_go_through_the_role_writer()
    {
        // Roadmap 1.3 PR 7b: the service gives roles only for a Super user (the Super pages' jurisdiction admins); an agency
        // administrator's go through UserRoleAssignment and the role writer (SetUserRolesCommand, and the update request).
        var admin = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);

        var refused = await UpdateAsync(admin, officer, [RoleNames.Officer, RoleNames.Records]);
        Assert.Contains(refused.Errors, e => e.Code == "RolesThroughRequest");
        Assert.Contains((await UpdateAsync(admin, officer, [])).Errors, e => e.Code == "RolesThroughRequest");
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer));
    }

    private async Task<string?> StampOfAsync(ApplicationUser user)
    {
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetSecurityStampAsync((await users.FindByIdAsync(user.Id))!);
    }

    [Fact]
    public async Task A_Super_users_role_removal_keeps_an_agencys_last_administrator()
    {
        // The Super pages list every user holding Admin, an agency's own administrators included, and take it away through the
        // service: the last-administrator rule holds there too (1.3 PR 7b).
        using (var scope = _host.Provider.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            auth.Agencies.Add(Agency.CreateWithId(AgencyA, JurisdictionId, "Alpha Police", "ALP"));
            await auth.SaveChangesAsync();
        }
        var super = await HomelessUserAsync("super@platform.test", RoleNames.Super);
        var last = await UserAsync("admin@a.test", [RoleNames.Admin], AgencyA);

        var refused = await UpdateAsync(super, last, [RoleNames.Officer]);
        var error = Assert.Single(refused.Errors);
        Assert.Equal(LastAdministratorRule.Code, error.Code);
        Assert.StartsWith("Alpha Police would be left with no administrator", error.Description);
        Assert.Equal([RoleNames.Admin], await RolesOfAsync(last));

        await UserAsync("admin2@a.test", [RoleNames.Admin], AgencyA);
        Assert.True((await UpdateAsync(super, last, [RoleNames.Officer])).Succeeded);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(last));
    }

    [Fact]
    public async Task A_Super_users_save_or_delete_keeps_the_last_administrator_of_each_of_the_persons_agencies()
    {
        // 1.3R, R14: not by a role alone. The person is the second agency's only administrator, and one of two in their home agency.
        using (var scope = _host.Provider.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            auth.Agencies.AddRange(Agency.CreateWithId(AgencyA, JurisdictionId, "Alpha Police", "ALP"), Agency.CreateWithId(AgencyB, JurisdictionId, "Bravo Police", "BRV"));
            await auth.SaveChangesAsync();
        }
        var super = await HomelessUserAsync("super@platform.test", RoleNames.Super);
        var last = await UserAsync("admin@ab.test", [RoleNames.Admin], AgencyA, AgencyB);
        await UserAsync("admin2@a.test", [RoleNames.Admin], AgencyA);

        foreach (var refused in new[]
                 {
                     await UpdateAsync(super, last, [RoleNames.Admin], agencies: [AgencyA]),
                     await Service(super).UpdateAsync(last.Id, last.FirstName, last.LastName, last.Email!, isActive: false, last.AgencyId,
                         [RoleNames.Admin], [AgencyA, AgencyB]),
                     await Service(super).DeleteAsync(last.Id),
                 })
        {
            var error = Assert.Single(refused.Errors);
            Assert.Equal(LastAdministratorRule.Code, error.Code);
            Assert.StartsWith("Bravo Police would be left with no administrator", error.Description);
        }
        Assert.Equal(new[] { AgencyA, AgencyB }.Order(), (await AgenciesOfAsync(last)).Order());

        await UserAsync("admin@b.test", [RoleNames.Admin], AgencyB);
        Assert.True((await UpdateAsync(super, last, [RoleNames.Admin], agencies: [AgencyA])).Succeeded);
        Assert.Equal([AgencyA], await AgenciesOfAsync(last));
        Assert.True((await Service(super).DeleteAsync(last.Id)).Succeeded);
    }

    [Fact]
    public async Task A_Super_users_save_or_delete_whose_turn_is_not_had_in_time_is_refused_with_nothing_changed()
    {
        // A refusal the Super pages show; an exception would end the page.
        var super = await HomelessUserAsync("super@platform.test", RoleNames.Super);
        var officer = await UserAsync("officer@a.test", [RoleNames.Officer], AgencyA);

        _turnTakenElsewhere = true;
        foreach (var refused in new[]
                 {
                     await UpdateAsync(super, officer, [RoleNames.Supervisor]),
                     await Service(super).DeleteAsync(officer.Id),
                 })
            Assert.EndsWith("Nothing was changed. Try again in a moment.", Assert.Single(refused.Errors).Description);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer));

        _turnTakenElsewhere = false;
        Assert.True((await UpdateAsync(super, officer, [RoleNames.Supervisor])).Succeeded);
    }

    [Fact]
    public async Task A_Super_user_does_not_change_a_demo_accounts_roles_while_the_demo_is_on()
    {
        // The owner's ruling of 13 December, about 14:29 (#705): as the role writer refuses an agency administrator's change, the
        // service refuses a Super user's (the Super pages), a role given or taken away. The host's demo is on (Demo:Enabled unset).
        var super = await HomelessUserAsync("super@platform.test", RoleNames.Super);
        var visitor = await UserAsync("visitor-2@a.test", [RoleNames.Officer, RoleNames.Records], AgencyA);
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddClaimAsync((await users.FindByIdAsync(visitor.Id))!, new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));
        }

        foreach (var roles in new[] { [RoleNames.Officer], new[] { RoleNames.Officer, RoleNames.Records, RoleNames.Admin } })
        {
            var error = Assert.Single((await UpdateAsync(super, visitor, roles)).Errors);
            Assert.Equal((Modules.Records.Application.Users.UserAccountRefusals.DemoAccountCode,
                    Modules.Records.Application.Users.UserAccountRefusals.DemoAccountRolesNotChanged),
                (error.Code, error.Description));
        }
        Assert.Equal([RoleNames.Officer, RoleNames.Records], (await RolesOfAsync(visitor)).Order(StringComparer.Ordinal));

        // The same roles are no change, and an account that is not a demo account is changed as before.
        Assert.True((await UpdateAsync(super, visitor, [RoleNames.Records, RoleNames.Officer], firstName: "Renamed")).Succeeded);
        var ordinary = await UserAsync("officer-2@a.test", [RoleNames.Officer], AgencyA);
        Assert.True((await UpdateAsync(super, ordinary, [RoleNames.Officer, RoleNames.Records])).Succeeded);
        Assert.Equal([RoleNames.Officer, RoleNames.Records], (await RolesOfAsync(ordinary)).Order(StringComparer.Ordinal));

        // With the demo off, a visitor's account is an ordinary one.
        var demoOff = new ConfigurationBuilder()
            .AddConfiguration(_host.Configuration)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Demo:Enabled"] = "false" })
            .Build();
        Assert.True((await Service(super, demoOff).UpdateAsync(visitor.Id, visitor.FirstName, visitor.LastName, visitor.Email!,
            isActive: true, visitor.AgencyId, [RoleNames.Officer], [visitor.AgencyId])).Succeeded);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(visitor));
    }

    [Fact]
    public async Task A_Super_user_does_not_change_a_demo_accounts_agencies_while_the_demo_is_on()
    {
        // The owner's ruling of 13 December, about 16:09 (Q4): the service refuses it for any caller, here a Super user (the
        // Super pages' path), before anything is written. The host's demo is on (Demo:Enabled unset).
        var super = await HomelessUserAsync("super@platform.test", RoleNames.Super);
        var visitor = await UserAsync("visitor-3@a.test", [RoleNames.Officer], AgencyA);
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddClaimAsync((await users.FindByIdAsync(visitor.Id))!, new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));
        }

        foreach (var (home, agencies) in new[] { (AgencyA, new[] { AgencyA, AgencyB }), (AgencyB, new[] { AgencyB }) })
        {
            var error = Assert.Single((await Service(super).UpdateAsync(visitor.Id, visitor.FirstName, visitor.LastName, visitor.Email!,
                isActive: true, home, [RoleNames.Officer], agencies)).Errors);
            Assert.Equal((Modules.Records.Application.Users.UserAccountRefusals.DemoAccountCode,
                    Modules.Records.Application.Users.UserAccountRefusals.DemoAccountAgenciesNotChanged),
                (error.Code, error.Description));
        }
        Assert.Equal([AgencyA], await AgenciesOfAsync(visitor));

        // Its agencies as they are, the rest of the account is changed as before.
        Assert.True((await UpdateAsync(super, visitor, [RoleNames.Officer], firstName: "Renamed")).Succeeded);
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

    /// <summary>The service as <paramref name="caller"/>, signed in with their roles, under the host's configuration unless given.</summary>
    private UserManagementService Service(ApplicationUser caller, IConfiguration? configuration = null)
    {
        var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = users.GetRolesAsync(users.FindByIdAsync(caller.Id).GetAwaiter().GetResult()!).GetAwaiter().GetResult();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, caller.Id), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));
        return new UserManagementService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            configuration ?? _host.Configuration,
            new UserAdministrationCaller(new FixedAuthState(principal), new Microsoft.AspNetCore.Http.HttpContextAccessor(),
                scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>()),
            WebOrigin,
            NullLogger<UserManagementService>.Instance);
    }

    public void Dispose() => _host.Dispose();

    /// <summary>The administrator's circuit, as <c>UiAuditOrigin</c> reports it.</summary>
    private static readonly FixedAuditOrigin WebOrigin = new(AuditSources.Web, "203.0.113.7", "session-of-the-admin");

    private sealed class KeptElsewhere : IAccessChangeLock
    {
        public Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default) =>
            throw new TimeoutException();
    }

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

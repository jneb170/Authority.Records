using Shared.Infrastructure.Audit.Integrity;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.4, D14 (CJIS AU-2 c (3) and (4)), through the production Identity wiring and the accounts interceptor: every
/// change saved to the accounts database is an Account row, attributed to each agency the account belongs to (D19),
/// naming what changed and never a secret.
/// </summary>
public sealed class AccountAuditTests : IDisposable
{
    private const string Password = "Amber-Harbor-Lantern-7";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly CapturingAuditWriter _audit = new();
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _jurisdictionId;
    private readonly Guid _agencyA;
    private readonly Guid _agencyB;

    public AccountAuditTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        // As AddInfrastructure registers it.
        services.AddScoped<AccountAuditInterceptor>();
        services.AddDbContext<AuthDbContext>((sp, o) => o.UseSqlite(_connection).AddInterceptors(sp.GetRequiredService<AccountAuditInterceptor>()));
        services.AddRecordsIdentity();
        // The keyed tokenizer, as AddInfrastructure registers it (roadmap 1.4 PR 5b).
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddAuditIdentifierTokens();
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_adminId));
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(new NoAuthentication()));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Database.EnsureCreated();
        var jurisdiction = Jurisdiction.Create("Travis County", "TX", "TRAVIS");
        db.Jurisdictions.Add(jurisdiction);
        var a = Agency.Create(jurisdiction.Id, "Austin Police Department", "APD");
        var b = Agency.Create(jurisdiction.Id, "Travis County Sheriff", "TCSO");
        db.Agencies.AddRange(a, b);
        db.SaveChanges();
        (_jurisdictionId, _agencyA, _agencyB) = (jurisdiction.Id, a.Id, b.Id);
        _audit.Clear();
    }

    private IReadOnlyList<AuditAccessEntry> AccountRows => _audit.Entries.Where(e => e.Category == AuditCategories.Account).ToList();

    [Fact]
    public async Task Creating_an_account_is_one_row_in_its_agency_with_no_secret()
    {
        var user = await CreateUserAsync("officer@example.com");

        var row = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.AccountCreated, row.ActionType);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal("Account created.", row.Message);
        Assert.Equal(_adminId, row.UserId);
        Assert.Equal(_agencyA, row.AgencyId);
        Assert.Equal(_jurisdictionId, row.JurisdictionId);
        Assert.Equal(AuditSubject.ById(AuditSubjects.User, Guid.Parse(user.Id)), Assert.Single(row.Subjects));

        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.True(payload.GetProperty("PasswordSet").GetBoolean());
        Assert.Equal("Test", payload.GetProperty("FirstName").GetString());
        // An e-mail address is its token under the identifier key; a user name under the user-name key (PR 5b).
        var email = payload.GetProperty("Email").GetString();
        var userName = payload.GetProperty("UserName").GetString();
        Assert.Equal(_provider.GetRequiredService<IAuditIdentifierTokenizer>().Tokenize(AuditIdentifier.Email, "officer@example.com"), email);
        Assert.True(AuditIdentifierTokens.IsToken(userName));
        Assert.Equal(AuditIdentifierTokens.KeyTag(_provider.GetRequiredService<AuditUserNameKeyRing>().Current().Id),
            AuditIdentifierTokens.KeyTagOf(userName));
        Assert.NotEqual(AuditIdentifierTokens.KeyTagOf(email), AuditIdentifierTokens.KeyTagOf(userName));
        Assert.DoesNotContain("officer", row.Payload);
        Assert.DoesNotContain(user.PasswordHash!, row.Payload);
        Assert.DoesNotContain(user.SecurityStamp!, row.Payload);
        Assert.DoesNotContain("PasswordHash", row.Payload);
    }

    [Fact]
    public async Task An_update_names_only_the_columns_that_changed()
    {
        // UserStore.UpdateAsync marks every column of the user; only the one that differs is a change.
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            loaded.FirstName = "Taylor";
            Assert.True((await users.UpdateAsync(loaded)).Succeeded);
        });

        var row = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.AccountChanged, row.ActionType);
        Assert.Equal("Account changed: FirstName.", row.Message);
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal(["FirstName"], payload.GetProperty("Changed").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Test", payload.GetProperty("From").GetProperty("FirstName").GetString());
        Assert.Equal("Taylor", payload.GetProperty("To").GetProperty("FirstName").GetString());
    }

    [Fact]
    public async Task An_account_attached_rather_than_loaded_is_compared_with_the_database()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        ApplicationUser detached;
        using (var scope = _provider.CreateScope())
            detached = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        detached.LastName = "Morgan";

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.Users.Update(detached);
            await db.SaveChangesAsync();
        }

        var row = Assert.Single(AccountRows);
        Assert.Equal("Account changed: LastName.", row.Message);
    }

    [Fact]
    public async Task A_change_to_an_account_in_two_agencies_is_written_to_each()
    {
        var user = await CreateUserAsync("officer@example.com");
        await WithDbAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB)));
        _audit.Clear();

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            loaded.IsActive = false;
            await users.UpdateAsync(loaded);
        });

        var rows = AccountRows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("Account deactivated.", r.Message));
        Assert.Equal(new HashSet<Guid?> { _agencyA, _agencyB }, rows.Select(r => r.AgencyId).ToHashSet());
        Assert.Single(rows.Select(r => r.CorrelationId).Distinct());
    }

    [Fact]
    public async Task A_membership_removed_is_told_to_the_agency_it_was_in()
    {
        var user = await CreateUserAsync("officer@example.com");
        await WithDbAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB)));
        _audit.Clear();

        await WithDbAsync(async db => db.UserAgencies.Remove(await db.UserAgencies.SingleAsync(m => m.UserId == user.Id)));

        var rows = AccountRows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(AccountActions.AgencyMembershipChanged, r.ActionType);
            Assert.Equal("Removed from agency TCSO.", r.Message);
            Assert.Contains(AuditSubject.ById(AuditSubjects.Agency, _agencyB), r.Subjects);
        });
        Assert.Contains(rows, r => r.AgencyId == _agencyB);
    }

    [Fact]
    public async Task A_membership_removed_and_added_back_in_one_save_is_no_change()
    {
        // UserManagementService.UpdateAsync replaces a user's memberships wholesale; the ones it keeps did not change.
        var user = await CreateUserAsync("officer@example.com");
        await WithDbAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB)));
        _audit.Clear();

        await WithDbAsync(async db =>
        {
            db.UserAgencies.RemoveRange(await db.UserAgencies.Where(m => m.UserId == user.Id).ToListAsync());
            db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB));
        });

        Assert.Empty(AccountRows);
    }

    [Fact]
    public async Task A_deactivation_that_rotates_the_stamp_reads_as_a_deactivation()
    {
        // As UserManagementService deactivates: the flag and a new security stamp in one save.
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            loaded.IsActive = false;
            Assert.True((await users.UpdateSecurityStampAsync(loaded)).Succeeded);
        });

        var row = Assert.Single(AccountRows);
        Assert.Equal("Account deactivated.", row.Message);
        Assert.Contains("SecurityStamp", JsonDocument.Parse(row.Payload).RootElement.GetProperty("Changed").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_password_rehashed_when_checked_says_the_password_did_not_change()
    {
        var user = await CreateUserAsync("officer@example.com");
        var old = new PasswordHasher<ApplicationUser>(Microsoft.Extensions.Options.Options.Create(
            new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 }));
        await WithDbAsync(async db => (await db.Users.SingleAsync(u => u.Id == user.Id)).PasswordHash = old.HashPassword(user, Password));
        _audit.Clear();

        await WithUsersAsync(async users => Assert.True(await users.CheckPasswordAsync((await users.FindByIdAsync(user.Id))!, Password)));

        var row = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.PasswordChanged, row.ActionType);
        Assert.Equal("Password re-hashed in a newer format; the password did not change.", row.Message);
    }

    [Fact]
    public async Task A_super_leaving_an_agency_is_told_to_that_agency()
    {
        var user = await CreateUserAsync("officer@example.com");
        await WithRolesAsync(roles => roles.CreateAsync(new IdentityRole(RoleNames.Super)));
        await WithUsersAsync(async users => await users.AddToRoleAsync((await users.FindByIdAsync(user.Id))!, RoleNames.Super));
        await WithDbAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB)));
        _audit.Clear();

        await WithDbAsync(async db => db.UserAgencies.Remove(await db.UserAgencies.SingleAsync(m => m.UserId == user.Id)));

        var row = Assert.Single(AccountRows);
        Assert.Equal("Removed from agency TCSO.", row.Message);
        Assert.Equal(_agencyB, row.AgencyId);
    }

    [Fact]
    public async Task A_deleted_account_names_the_roles_it_held()
    {
        // The database deletes its roles with it, so they are named on the account's row.
        var user = await CreateUserAsync("officer@example.com");
        await WithRolesAsync(roles => roles.CreateAsync(new IdentityRole("Supervisor")));
        await WithUsersAsync(async users => await users.AddToRoleAsync((await users.FindByIdAsync(user.Id))!, "Supervisor"));
        _audit.Clear();

        await WithUsersAsync(async users => Assert.True((await users.DeleteAsync((await users.FindByIdAsync(user.Id))!)).Succeeded));

        var row = Assert.Single(AccountRows, r => r.ActionType == AccountActions.AccountDeleted);
        Assert.Equal(["Supervisor"], JsonDocument.Parse(row.Payload).RootElement.GetProperty("Roles").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_users_own_password_change_is_one_row_without_the_password()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        await WithUsersAsync(async users =>
            Assert.True((await users.ChangePasswordAsync((await users.FindByIdAsync(user.Id))!, Password, "N3w-Passw0rd!")).Succeeded));

        var row = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.PasswordChanged, row.ActionType);
        Assert.Equal("Password changed, with the current password.", row.Message);
        Assert.DoesNotContain("N3w-Passw0rd", row.Payload);
        Assert.DoesNotContain("Hash", row.Payload);
    }

    [Fact]
    public async Task A_wrong_current_password_is_a_refused_change_with_its_code_only()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        await WithUsersAsync(async users =>
            Assert.False((await users.ChangePasswordAsync((await users.FindByIdAsync(user.Id))!, "wrong-Passw0rd!", "N3w-Passw0rd!")).Succeeded));

        var row = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.PasswordChangeFailed, row.ActionType);
        Assert.Equal(AuditOutcomes.Rejected, row.Outcome);
        Assert.Equal("Password change refused (PasswordMismatch).", row.Message);
        Assert.Equal(_agencyA, row.AgencyId);
        Assert.DoesNotContain("Passw0rd", row.Payload);
        Assert.Equal(["PasswordMismatch"], JsonDocument.Parse(row.Payload).RootElement.GetProperty("Errors").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_reset_says_it_was_a_reset_and_who_made_it()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            var token = await users.GeneratePasswordResetTokenAsync(loaded);
            Assert.True((await users.ResetPasswordAsync(loaded, token, "N3w-Passw0rd!")).Succeeded);
        });

        var row = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.PasswordChanged, row.ActionType);
        Assert.Equal("Password reset.", row.Message);
        Assert.Equal(_adminId, row.UserId);
    }

    [Fact]
    public async Task A_role_granted_and_revoked_are_named()
    {
        var user = await CreateUserAsync("officer@example.com");
        await WithRolesAsync(roles => roles.CreateAsync(new IdentityRole("Supervisor")));
        _audit.Clear();

        await WithUsersAsync(async users => await users.AddToRoleAsync((await users.FindByIdAsync(user.Id))!, "Supervisor"));
        await WithUsersAsync(async users => await users.RemoveFromRoleAsync((await users.FindByIdAsync(user.Id))!, "Supervisor"));

        Assert.Collection(AccountRows,
            r => { Assert.Equal(AccountActions.RoleGranted, r.ActionType); Assert.Equal("Role Supervisor granted.", r.Message); },
            r => { Assert.Equal(AccountActions.RoleRevoked, r.ActionType); Assert.Equal("Role Supervisor revoked.", r.Message); });
    }

    [Fact]
    public async Task What_an_agency_says_of_a_person_is_told_to_that_agency_alone_with_what_it_said_before()
    {
        // 1.3R PR 5c (R27): the officer belongs to both agencies, and is the second one's contractor.
        var user = await CreateUserAsync("officer@example.com");
        await WithDbAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB)));
        _audit.Clear();

        await WithDbAsync(db => db.UserAgencyAttributes.Add(UserAgencyAttributes.Create(user.Id, _agencyB, UserAffiliation.Agency)));
        await ChangeAsync((_, marker) => marker.SetAffiliation(UserAffiliation.NonAgency));
        await ChangeAsync((_, marker) => marker.SetAffiliation(UserAffiliation.NonAgency));
        await ChangeAsync((db, marker) => db.UserAgencyAttributes.Remove(marker));

        var rows = AccountRows;
        Assert.Equal(
            [
                "Marked as agency personnel in agency TCSO.",
                "Marked as non-agency personnel in agency TCSO (was agency personnel).",
                "No longer marked as agency or non-agency personnel in agency TCSO (was non-agency personnel).",
            ],
            rows.Select(r => r.Message));
        Assert.All(rows, r =>
        {
            Assert.Equal((AccountActions.AffiliationChanged, (Guid?)_agencyB), (r.ActionType, r.AgencyId));
            Assert.Equal([AuditSubject.ById(AuditSubjects.User, Guid.Parse(user.Id)), AuditSubject.ById(AuditSubjects.Agency, _agencyB)], r.Subjects);
        });
        var changed = JsonDocument.Parse(rows[1].Payload).RootElement;
        Assert.Equal(("Agency", "NonAgency"), (changed.GetProperty("From").GetString(), changed.GetProperty("To").GetString()));

        Task ChangeAsync(Action<AuthDbContext, UserAgencyAttributes> change) =>
            WithDbAsync(async db => change(db, await db.UserAgencyAttributes.SingleAsync(a => a.UserId == user.Id && a.AgencyId == _agencyB)));
    }

    [Fact]
    public async Task A_role_given_for_dates_is_told_to_its_agency_alone_with_its_days_and_what_became_of_it()
    {
        // 1.3R PR 5b (R24): the officer belongs to both agencies, and what they hold in one is not the other's to read.
        var user = await CreateUserAsync("officer@example.com");
        await WithDbAsync(db => db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB)));
        _audit.Clear();
        var today = new DateOnly(2026, 12, 14);
        var now = new DateTime(2026, 12, 14, 18, 0, 0, DateTimeKind.Utc);
        var given = RoleAssignment.Give(user.Id, _agencyB, "custom-abc123def456", today, today.AddDays(30), today, _adminId, now);
        var coming = RoleAssignment.Give(user.Id, _agencyB, RoleNames.Supervisor, today.AddDays(3), null, today, _adminId, now);
        given.Note = new("Reserve officer", [Permissions.RestrictedJuvenile]);

        // The stamp that ends their sessions moves with it, and is no row of its own.
        await WithDbAsync(async db =>
        {
            db.RoleAssignments.Add(given);
            (await db.Users.SingleAsync(u => u.Id == user.Id)).SecurityStamp = "MOVED";
        });
        await WithDbAsync(db => db.RoleAssignments.Add(coming));
        await ChangeAsync(given.Id, a => a.End(today.AddDays(9), today, _adminId, now));
        await ChangeAsync(given.Id, a => a.Revoke(today, _adminId, now));
        await ChangeAsync(coming.Id, a => a.Cancel(today, _adminId, now));

        Assert.Equal(
            [
                (AccountActions.RoleGranted, "Role custom-abc123def456 (\"Reserve officer\") given in agency TCSO from 2026-12-14 to 2027-01-13. Confirmed: restricted.juvenile."),
                (AccountActions.RoleGranted, "Role Supervisor given in agency TCSO from 2026-12-17, with no last day."),
                (AccountActions.RoleEnded, "Role custom-abc123def456 (\"Reserve officer\") in agency TCSO now ends 2026-12-23."),
                (AccountActions.RoleRevoked, "Role custom-abc123def456 (\"Reserve officer\") in agency TCSO revoked, from 2026-12-14."),
                (AccountActions.RoleRevoked, "Role Supervisor in agency TCSO, from 2026-12-17, with no last day, cancelled."),
            ],
            AccountRows.Select(r => (r.ActionType, r.Message)));
        Assert.All(AccountRows, r => Assert.Equal(_agencyB, r.AgencyId));
        var ended = JsonDocument.Parse(AccountRows[2].Payload).RootElement;
        Assert.Equal((given.Id, "2026-12-23", "2027-01-13"), (ended.GetProperty("AssignmentId").GetGuid(),
            ended.GetProperty("EndsOn").GetString(), ended.GetProperty("EndedBefore").GetString()));

        Task ChangeAsync(Guid id, Action<RoleAssignment> change) => WithDbAsync(async db =>
        {
            var assignment = await db.RoleAssignments.SingleAsync(a => a.Id == id);
            assignment.Note = id == given.Id ? new("Reserve officer", []) : new("Supervisor", []);
            change(assignment);
        });
    }

    [Fact]
    public async Task A_super_account_belongs_to_no_agency_but_becoming_one_is_told_to_its_agency()
    {
        var user = await CreateUserAsync("officer@example.com");
        await WithRolesAsync(roles => roles.CreateAsync(new IdentityRole(RoleNames.Super)));
        _audit.Clear();

        await WithUsersAsync(async users => await users.AddToRoleAsync((await users.FindByIdAsync(user.Id))!, RoleNames.Super));
        var granted = Assert.Single(AccountRows);
        Assert.Equal(_agencyA, granted.AgencyId);
        Assert.Equal("Warning", granted.Severity);
        _audit.Clear();

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            loaded.FirstName = "Root";
            await users.UpdateAsync(loaded);
        });
        var changed = Assert.Single(AccountRows);
        Assert.Null(changed.AgencyId);
        Assert.Null(changed.JurisdictionId);
    }

    [Fact]
    public async Task What_a_sign_in_writes_to_the_account_is_left_to_its_sign_in_rows()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        using (var scope = RequestScope())
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            var loaded = (await signIn.UserManager.FindByIdAsync(user.Id))!;
            for (var i = 0; i < 5; i++)
                await signIn.CheckPasswordSignInAsync(loaded, "wrong", lockoutOnFailure: true);
        }

        Assert.Empty(AccountRows);
        Assert.NotEmpty(_audit.Entries.Where(e => e.Category == AuditCategories.Authentication));

        // The same columns moved by an administrator are recorded.
        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            await users.SetLockoutEndDateAsync(loaded, null);
            await users.ResetAccessFailedCountAsync(loaded);
        });
        Assert.Contains(AccountRows, r => r.Message == "Account unlocked.");
    }

    [Fact]
    public async Task A_second_factor_is_named_and_its_key_never_written()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        string? key = null;
        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            await users.ResetAuthenticatorKeyAsync(loaded);
            key = await users.GetAuthenticatorKeyAsync(loaded);
            await users.SetTwoFactorEnabledAsync(loaded, true);
            await users.GenerateNewTwoFactorRecoveryCodesAsync(loaded, 10);
        });

        var rows = AccountRows;
        Assert.Equal(["Authenticator key set.", "Second factor turned on.", "Recovery codes replaced."], rows.Select(r => r.Message));
        Assert.All(rows, r => Assert.Equal(AccountActions.AuthenticatorChanged, r.ActionType));
        Assert.All(rows, r => Assert.DoesNotContain(key!, r.Payload));
    }

    [Fact]
    public async Task The_last_authenticator_code_used_is_in_no_row()
    {
        // Roadmap 1.5 PR 5a: the sign-in rows describe a code's use; the account's rows neither change for it nor name it.
        var user = await CreateUserAsync("officer@example.com");
        Assert.DoesNotContain(nameof(ApplicationUser.LastAuthenticatorStep), Assert.Single(AccountRows).Payload);
        _audit.Clear();

        await WithDbAsync(db => db.Users.ExecuteUpdateAsync(set => set.SetProperty(u => u.LastAuthenticatorStep, (long?)59_409_120)));
        Assert.Empty(AccountRows);

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            loaded.LastName = "Renamed";
            await users.UpdateAsync(loaded);
            await users.DeleteAsync(loaded);
        });
        Assert.Equal([AccountActions.AccountChanged, AccountActions.AccountDeleted], AccountRows.Select(r => r.ActionType));
        Assert.All(AccountRows, r => Assert.DoesNotContain(nameof(ApplicationUser.LastAuthenticatorStep), r.Payload + r.Message));
    }

    [Fact]
    public async Task An_agency_change_goes_to_the_agency_and_a_jurisdiction_change_to_each_of_its_agencies()
    {
        await WithDbAsync(async db => (await db.Agencies.SingleAsync(a => a.Id == _agencyA)).Update("Austin PD", "APD"));
        var agencyRow = Assert.Single(AccountRows);
        Assert.Equal(AccountActions.AgencyChanged, agencyRow.ActionType);
        Assert.Equal("Agency APD changed: Name.", agencyRow.Message);
        Assert.Equal(_agencyA, agencyRow.AgencyId);
        Assert.Equal("Austin PD", JsonDocument.Parse(agencyRow.Payload).RootElement.GetProperty("To").GetProperty("Name").GetString());
        _audit.Clear();

        await WithDbAsync(async db => (await db.Jurisdictions.SingleAsync()).Update("Travis County", "TX", "TRV"));
        var rows = AccountRows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(AccountActions.JurisdictionChanged, r.ActionType));
        Assert.Equal(new HashSet<Guid?> { _agencyA, _agencyB }, rows.Select(r => r.AgencyId).ToHashSet());
    }

    [Fact]
    public async Task A_save_that_fails_writes_nothing()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Clear();

        await Assert.ThrowsAsync<DbUpdateException>(() => WithDbAsync(db =>
        {
            // A membership in an agency that does not exist breaks no key, so a duplicate key it is.
            db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, _agencyB));
            db.Database.ExecuteSqlRaw("INSERT INTO UserAgencies (UserId, AgencyId) VALUES ({0}, {1})", user.Id, _agencyB);
        }));

        Assert.Empty(AccountRows);
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_leaves_the_change_saved()
    {
        var user = await CreateUserAsync("officer@example.com");
        _audit.Fail = _ => new InvalidOperationException("The audit database is unavailable.");

        await WithUsersAsync(async users =>
        {
            var loaded = (await users.FindByIdAsync(user.Id))!;
            loaded.FirstName = "Taylor";
            Assert.True((await users.UpdateAsync(loaded)).Succeeded);
        });

        await WithDbAsync(async db => Assert.Equal("Taylor", (await db.Users.SingleAsync(u => u.Id == user.Id)).FirstName));
    }

    [Fact]
    public async Task The_account_layer_tells_a_watching_caller_it_recorded_a_password_attempt()
    {
        var user = await CreateUserAsync("officer@example.com");

        using var watch = AccountChangeWatch.Begin();
        await WithUsersAsync(async users => await users.ChangePasswordAsync((await users.FindByIdAsync(user.Id))!, "wrong", "N3w-Passw0rd!"));

        Assert.True(watch.Recorded);
    }

    // ------------------------------------------------------------------

    private async Task<ApplicationUser> CreateUserAsync(string email)
    {
        ApplicationUser? created = null;
        await WithUsersAsync(async users =>
        {
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FirstName = "Test",
                LastName = "User",
                IsActive = true,
                JurisdictionId = _jurisdictionId,
                AgencyId = _agencyA,
            };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            created = user;
        });
        return created!;
    }

    private async Task WithUsersAsync(Func<UserManager<ApplicationUser>, Task> act)
    {
        using var scope = _provider.CreateScope();
        await act(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    private async Task WithRolesAsync(Func<RoleManager<IdentityRole>, Task> act)
    {
        using var scope = _provider.CreateScope();
        await act(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
    }

    private Task WithDbAsync(Action<AuthDbContext> act) => WithDbAsync(db => { act(db); return Task.CompletedTask; });

    private async Task WithDbAsync(Func<AuthDbContext, Task> act)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await act(db);
        await db.SaveChangesAsync();
    }

    private IServiceScope RequestScope()
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = new ClaimsPrincipal(new ClaimsIdentity()) };
        return scope;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class NoAuthentication : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Task.FromResult(AuthenticateResult.NoResult());
        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }
}

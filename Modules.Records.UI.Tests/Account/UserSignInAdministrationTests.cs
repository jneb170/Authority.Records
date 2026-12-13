using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Account;

/// <summary>Admin release of a locked account (CJIS AC-7) and reset of a lost authenticator app.</summary>
public sealed class UserSignInAdministrationTests : IDisposable
{
    private readonly IdentityTestHost _host = new();

    [Fact]
    public async Task Unlock_ClearsLockout_AndShowsInTheUserList()
    {
        var user = await _host.CreateUserAsync("officer@example.test");
        await LockOutAsync(user.Id);
        Assert.True((await GetDtoAsync(user.Id, AsSuper())).IsLockedOut);

        var result = await Service(AsSuper()).UnlockAsync(user.Id);

        Assert.True(result.Succeeded);
        var stored = await FindAsync(user.Id);
        Assert.Null(stored.LockoutEnd);
        Assert.Equal(0, stored.AccessFailedCount);
        Assert.False((await GetDtoAsync(user.Id, AsSuper())).IsLockedOut);
    }

    [Fact]
    public async Task ResetMfa_TurnsOffTheSecondFactor_ReplacesTheKey_AndRotatesTheStamp()
    {
        var user = await _host.CreateUserAsync("officer@example.test");
        string? keyBefore;
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var stored = (await users.FindByIdAsync(user.Id))!;
            await users.ResetAuthenticatorKeyAsync(stored);
            await users.SetTwoFactorEnabledAsync(stored, true);
            keyBefore = await users.GetAuthenticatorKeyAsync(stored);
        }
        var before = await FindAsync(user.Id);
        Assert.True((await GetDtoAsync(user.Id, AsSuper())).MfaEnabled);

        var result = await Service(AsSuper()).ResetMfaAsync(user.Id);

        Assert.True(result.Succeeded);
        var after = await FindAsync(user.Id);
        Assert.False(after.TwoFactorEnabled);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.NotEqual(keyBefore, await users.GetAuthenticatorKeyAsync((await users.FindByIdAsync(user.Id))!));
        }
        // Roadmap 1.5 (D14; IA-5(1)(a)(2)): a new password with the new enrolment.
        Assert.Equal(PasswordChangeReasons.Recovery, after.PasswordChangeRequired);
        Assert.Null(after.TemporaryPasswordExpiresUtc);
    }

    [Fact]
    public async Task ResetMfa_KeepsAPendingTemporaryPassword_TheStricterReason()
    {
        var user = await _host.CreateUserAsync("officer@example.test");
        var reset = await Service(AsSuper()).ResetPasswordAsync(user.Id);
        Assert.True(reset.Result.Succeeded);
        var expires = (await FindAsync(user.Id)).TemporaryPasswordExpiresUtc;

        Assert.True((await Service(AsSuper()).ResetMfaAsync(user.Id)).Succeeded);

        var after = await FindAsync(user.Id);
        Assert.Equal(PasswordChangeReasons.Temporary, after.PasswordChangeRequired);
        Assert.Equal(expires, after.TemporaryPasswordExpiresUtc);
    }

    [Fact]
    public async Task ResetPassword_GeneratesATemporaryPasswordThatWorksForSevenDays_AndRotatesTheStamp()
    {
        var user = await _host.CreateUserAsync("officer@example.test");
        var before = await FindAsync(user.Id);

        var reset = await Service(AsSuper()).ResetPasswordAsync(user.Id);

        Assert.True(reset.Result.Succeeded);
        var after = await FindAsync(user.Id);
        Assert.Equal(PasswordChangeReasons.Temporary, after.PasswordChangeRequired);
        var expires = Assert.IsType<DateTime>(after.TemporaryPasswordExpiresUtc);
        var lifetime = expires - DateTime.UtcNow;
        Assert.InRange(lifetime, TemporaryPasswords.Lifetime - TimeSpan.FromMinutes(5), TemporaryPasswords.Lifetime);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var stored = (await users.FindByIdAsync(user.Id))!;
        Assert.True(await users.CheckPasswordAsync(stored, reset.TemporaryPassword!));
        Assert.False(await users.CheckPasswordAsync(stored, IdentityTestHost.Password));
    }

    [Fact]
    public async Task Create_WithATypedPassword_MarksItTemporaryAsWell()
    {
        // The overload kept for the Super jurisdiction-administrators page until classic B13: the typed password is a
        // temporary one too (roadmap 1.5, D14).
        const string TypedPassword = "Harbor-Willow-Signal-4";
        var (result, userId) = await Service(AsSuper()).CreateAsync("Pat", "Lee", "pat.lee@example.test", TypedPassword,
            Guid.NewGuid(), Guid.NewGuid(), [], []);

        Assert.True(result.Succeeded);
        var user = await FindAsync(userId!);
        Assert.Equal(PasswordChangeReasons.Temporary, user.PasswordChangeRequired);
        Assert.InRange(user.TemporaryPasswordExpiresUtc!.Value - DateTime.UtcNow,
            TemporaryPasswords.Lifetime - TimeSpan.FromMinutes(5), TemporaryPasswords.Lifetime);
    }

    [Fact]
    public async Task Create_GeneratesATemporaryPasswordThatWorksForSevenDays()
    {
        var created = await Service(AsSuper()).CreateAsync("Pat", "Lee", "pat.lee@example.test", Guid.NewGuid(), Guid.NewGuid(), [], []);

        Assert.True(created.Result.Succeeded);
        var user = await FindAsync(created.UserId!);
        Assert.Equal(PasswordChangeReasons.Temporary, user.PasswordChangeRequired);
        Assert.InRange(user.TemporaryPasswordExpiresUtc!.Value - DateTime.UtcNow,
            TemporaryPasswords.Lifetime - TimeSpan.FromMinutes(5), TemporaryPasswords.Lifetime);
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.CheckPasswordAsync((await users.FindByIdAsync(created.UserId!))!, created.TemporaryPassword!));
    }

    [Fact]
    public async Task ResetPassword_OfTheCallersOwnAccount_IsRefused_AndChangesNothing()
    {
        // The owner's ruling of 13 December (classic B1a): the classic page's reset of one's own password would skip the check
        // of the current one (roadmap 1.5, D15), so the service refuses it, for the page as for the API.
        var user = await _host.CreateUserAsync("self@example.test");
        var before = await FindAsync(user.Id);
        var self = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Role, AgencyMembership.SuperRole)], "test"));

        var reset = await Service(self).ResetPasswordAsync(user.Id);

        var error = Assert.Single(reset.Result.Errors);
        Assert.Equal((Modules.Records.Application.Users.UserAccountRefusals.OwnPasswordCode,
            Modules.Records.Application.Users.OwnPasswordResetRefusedException.Text), (error.Code, error.Description));
        Assert.Null(reset.TemporaryPassword);
        var after = await FindAsync(user.Id);
        Assert.Equal((before.SecurityStamp, (string?)null), (after.SecurityStamp, after.PasswordChangeRequired));
    }

    [Fact]
    public async Task ResetMfa_OfTheCallersOwnAccount_IsRefused_AndChangesNothing()
    {
        // The owner's ruling of 13 December (classic B1b, #702): one's own authenticator app is reset on one's two-step sign-in
        // page, which asks for the second factor, so the service refuses it here, as it does one's own password.
        var user = await _host.CreateUserAsync("own-app@example.test");
        var before = await FindAsync(user.Id);
        var self = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Role, AgencyMembership.SuperRole)], "test"));

        var result = await Service(self).ResetMfaAsync(user.Id);

        var error = Assert.Single(result.Errors);
        Assert.Equal((Modules.Records.Application.Users.UserAccountRefusals.OwnAuthenticatorCode,
            Modules.Records.Application.Users.OwnAuthenticatorResetRefusedException.Text), (error.Code, error.Description));
        var after = await FindAsync(user.Id);
        Assert.Equal((before.SecurityStamp, before.TwoFactorEnabled, (string?)null),
            (after.SecurityStamp, after.TwoFactorEnabled, after.PasswordChangeRequired));
    }

    [Fact]
    public async Task AdminOutsideTheUsersAgencies_IsRefused()
    {
        var user = await _host.CreateUserAsync("officer@example.test");
        await LockOutAsync(user.Id);
        var outsider = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, "Admin")], "test"));

        var unlock = await Service(outsider).UnlockAsync(user.Id);
        var reset = await Service(outsider).ResetMfaAsync(user.Id);

        Assert.Contains(unlock.Errors, e => e.Code == "OutsideAgency");
        Assert.Contains(reset.Errors, e => e.Code == "OutsideAgency");
        Assert.NotNull((await FindAsync(user.Id)).LockoutEnd);
    }

    private static ClaimsPrincipal AsSuper() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, AgencyMembership.SuperRole)], "test"));

    private async Task LockOutAsync(string userId)
    {
        using var scope = _host.CreateRequestScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = (await signIn.UserManager.FindByIdAsync(userId))!;
        for (var i = 0; i < 5; i++)
            await signIn.PasswordSignInAsync(user, "wrong", isPersistent: false, lockoutOnFailure: true);
        Assert.True(await signIn.UserManager.IsLockedOutAsync(user));
    }

    private async Task<ApplicationUser> FindAsync(string userId)
    {
        using var scope = _host.Provider.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!;
    }

    private async Task<UserDto> GetDtoAsync(string userId, ClaimsPrincipal caller)
        => (await Service(caller).GetByIdAsync(userId))!;

    private UserManagementService Service(ClaimsPrincipal caller)
    {
        var scope = _host.Provider.CreateScope();
        return new UserManagementService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            _host.Configuration,
            new UserAdministrationCaller(new FixedAuthState(caller), new Microsoft.AspNetCore.Http.HttpContextAccessor(),
                scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>()),
            Modules.Records.Application.Abstractions.Audit.SystemAuditOrigin.Instance,
            NullLogger<UserManagementService>.Instance);
    }

    public void Dispose() => _host.Dispose();

    private sealed class FixedAuthState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }
}

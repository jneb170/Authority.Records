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

    [Fact]
    public async Task An_agency_admin_sharing_an_agency_with_a_jurisdiction_admin_cannot_manage_them()
    {
        // A jurisdiction admin (no home agency, roadmap 1.26) is a member of the agency they set up, as is its first admin.
        var agency = Guid.NewGuid();
        var jurisdictionAdmin = await _host.CreateUserAsync("jurisdiction-admin@example.test", "Admin", agencyId: Guid.Empty);
        var agencyAdmin = await _host.CreateUserAsync("agency-admin@example.test", "Admin", agencyId: agency);
        using (var scope = _host.Provider.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            auth.UserAgencies.Add(ApplicationUserAgency.Create(jurisdictionAdmin.Id, agency));
            auth.UserAgencies.Add(ApplicationUserAgency.Create(agencyAdmin.Id, agency));
            await auth.SaveChangesAsync();
        }
        var caller = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, agencyAdmin.Id), new Claim(ClaimTypes.Role, "Admin"), new Claim("agency", agency.ToString())], "test"));

        Assert.Contains((await Service(caller).ResetPasswordAsync(jurisdictionAdmin.Id, "N3w-Passw0rd!x")).Errors, e => e.Code == "OutsideAgency");
        Assert.Contains((await Service(caller).ResetMfaAsync(jurisdictionAdmin.Id)).Errors, e => e.Code == "OutsideAgency");
        Assert.Contains((await Service(caller).DeleteAsync(jurisdictionAdmin.Id)).Errors, e => e.Code == "OutsideAgency");
        Assert.Contains((await Service(caller).UpdateAsync(jurisdictionAdmin.Id, "Test", "User", "jurisdiction-admin@example.test",
            isActive: false, Guid.Empty, ["Admin"], [agency])).Errors, e => e.Code == "OutsideAgency");
        Assert.True((await FindAsync(jurisdictionAdmin.Id)).IsActive);

        // A Super user still manages them.
        Assert.True((await Service(AsSuper()).ResetMfaAsync(jurisdictionAdmin.Id)).Succeeded);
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
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<AuthDbContext>(),
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            _host.Configuration,
            new FixedAuthState(caller),
            NullLogger<UserManagementService>.Instance);
    }

    public void Dispose() => _host.Dispose();

    private sealed class FixedAuthState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }
}

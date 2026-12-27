using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// <see cref="DemoSeederSignIn"/>: the scope a seeder works in while the app is open is signed in again as its account stands, so a
/// changed security stamp does not end the work, and nothing the account has lost is kept.
/// </summary>
public sealed class DemoSeederSignInTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_changed_stamp_ends_a_scope_that_is_not_renewed_and_not_one_that_is()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        await using var scope = await SignedInAsync(account);
        await using var signedIn = await DemoSeederSignIn.KeepAsync(scope.ServiceProvider, NullLogger.Instance, every: TimeSpan.FromHours(1));

        await ChangeAsync(account, (users, user) => users.UpdateSecurityStampAsync(user));
        Assert.False(await CheckAsync(await UserOfAsync(scope)), "the check still refuses a user from before the change");

        Assert.True(await signedIn.RenewOnceAsync());
        Assert.True(await CheckAsync(await UserOfAsync(scope)));
        Assert.Equal(account.UserId.ToString(), (await UserOfAsync(scope)).FindFirstValue(ClaimTypes.NameIdentifier));
    }

    [Fact]
    public async Task A_role_the_account_has_lost_is_not_kept()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        await using var scope = await SignedInAsync(account);
        await using var signedIn = await DemoSeederSignIn.KeepAsync(scope.ServiceProvider, NullLogger.Instance, every: TimeSpan.FromHours(1));
        Assert.True((await UserOfAsync(scope)).IsInRole(RoleNames.Officer));

        await ChangeAsync(account, (users, user) => users.RemoveFromRoleAsync(user, RoleNames.Officer));
        Assert.True(await signedIn.RenewOnceAsync());

        Assert.False((await UserOfAsync(scope)).IsInRole(RoleNames.Officer));
    }

    [Theory]
    [InlineData("deactivated")]
    [InlineData("must set a new password")]
    [InlineData("deleted")]
    [InlineData("moved to another agency")]
    [InlineData("moved to another jurisdiction")]
    public async Task An_account_that_may_not_work_any_more_is_signed_out(string change)
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        await using var scope = await SignedInAsync(account);
        await using var signedIn = await DemoSeederSignIn.KeepAsync(scope.ServiceProvider, NullLogger.Instance, every: TimeSpan.FromHours(1));

        await ChangeAsync(account, (users, user) =>
        {
            switch (change)
            {
                case "deleted":
                    return users.DeleteAsync(user);
                case "deactivated":
                    user.IsActive = false;
                    break;
                case "moved to another agency":
                    user.AgencyId = ApiTestHost.AgencyB;
                    break;
                case "moved to another jurisdiction":
                    user.JurisdictionId = Guid.NewGuid();
                    break;
                default:
                    user.PasswordChangeRequired = PasswordChangeReasons.Listed;
                    break;
            }
            return users.UpdateAsync(user);
        });

        Assert.False(await signedIn.RenewOnceAsync());
        Assert.False((await UserOfAsync(scope)).Identity!.IsAuthenticated);
    }

    [Fact]
    public void The_sign_in_is_renewed_well_before_the_check_comes_round() =>
        Assert.True(DemoSeederSignIn.RenewalInterval * 2 < ActiveUserSecurityStampValidator.ValidationInterval);

    private async Task<AsyncServiceScope> SignedInAsync(TestAccount account)
    {
        var scope = host.Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(account.UserId.ToString());
        await DemoSeederSignIn.SignInAsync(scope.ServiceProvider, user!);
        return scope;
    }

    private static async Task<ClaimsPrincipal> UserOfAsync(AsyncServiceScope scope) =>
        (await scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User;

    private async Task ChangeAsync(TestAccount account, Func<UserManager<ApplicationUser>, ApplicationUser, Task<IdentityResult>> change)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await change(users, (await users.FindByIdAsync(account.UserId.ToString()))!)).Succeeded);
    }

    private async Task<bool> CheckAsync(ClaimsPrincipal user)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await CircuitCheck.PassesAsync(
            (RevalidatingIdentityAuthenticationStateProvider)scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>(), user);
    }
}

/// <summary>The check <see cref="RevalidatingIdentityAuthenticationStateProvider"/> runs every minute, run now.</summary>
internal static class CircuitCheck
{
    public static async Task<bool> PassesAsync(RevalidatingIdentityAuthenticationStateProvider provider, ClaimsPrincipal user)
    {
        var check = typeof(RevalidatingIdentityAuthenticationStateProvider).GetMethod(
            "ValidateAuthenticationStateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return await (Task<bool>)check.Invoke(provider, [new AuthenticationState(user), CancellationToken.None])!;
    }
}

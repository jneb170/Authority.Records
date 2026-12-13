using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// Issue #91: any visitor could change the shared demo password, which rotated the security stamp and signed every other
/// visitor out. The own-change rule (<see cref="OwnPasswordChange"/>, roadmap 1.5 D15, behind <c>/account/set-password</c>)
/// must refuse it whatever the page shows, and still let an ordinary account change its own.
/// </summary>
public sealed class DemoPasswordChangeTests : IDisposable
{
    private const string NewPassword = "Quiet-Meadow-Copper-9";

    private readonly IdentityTestHost _host = new(new() { [DemoUserMatching.LoginEmailConfigKey] = "demo@example.test" });

    [Fact]
    public async Task SharedDemoAccount_CannotChangePassword()
    {
        var demo = await _host.CreateUserAsync("demo@example.test");
        var stampBefore = demo.SecurityStamp;

        var result = await ChangePasswordAsync(demo);

        Assert.Equal(OwnPasswordChangeOutcome.DemoAccount, result.Outcome);
        Assert.Equal(stampBefore, await GetStampAsync(demo.Id));
        Assert.True(await CheckPasswordAsync(demo.Id, IdentityTestHost.Password));
    }

    [Fact]
    public async Task DemoVisitorAccount_CannotChangePassword()
    {
        var visitor = await _host.CreateUserAsync("visitor-1@visitors.example.test");
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddClaimAsync((await users.FindByIdAsync(visitor.Id))!, new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));
        }

        var result = await ChangePasswordAsync(visitor);

        Assert.Equal(OwnPasswordChangeOutcome.DemoAccount, result.Outcome);
        Assert.True(await CheckPasswordAsync(visitor.Id, IdentityTestHost.Password));
    }

    [Fact]
    public async Task RegularAccount_CanStillChangePassword()
    {
        var user = await _host.CreateUserAsync("officer@example.test");

        var result = await ChangePasswordAsync(user);

        Assert.Equal(OwnPasswordChangeOutcome.Changed, result.Outcome);
        Assert.True(await CheckPasswordAsync(user.Id, NewPassword));
    }

    [Fact]
    public async Task SharedDemoAccount_IsAnOrdinaryAccount_WithTheDemoOff()
    {
        // With the demo off a demo account is an ordinary one (D16), as the confinement and the password rules treat it:
        // a reason it holds must be clearable here, or the account stays confined to /account/set-password for good.
        using var host = new IdentityTestHost(new()
        {
            [DemoUserMatching.LoginEmailConfigKey] = "demo@example.test",
            ["Demo:Enabled"] = "false",
        });
        var demo = await host.CreateUserAsync("demo@example.test");

        var result = await ChangePasswordAsync(demo, host);

        Assert.Equal(OwnPasswordChangeOutcome.Changed, result.Outcome);
    }

    /// <summary>The user's own change, in a request of a session the server holds open for them.</summary>
    private async Task<OwnPasswordChangeResult> ChangePasswordAsync(ApplicationUser user, IdentityTestHost? on = null)
    {
        var host = on ?? _host;
        var sessionId = await Api.ApiTestHost.NewSessionAsync(host.Provider, user);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.UserName!),
            new Claim(ClaimTypes.Email, user.Email!),
            new Claim(AuditClaims.SessionId, sessionId),
        ], IdentityConstants.ApplicationScheme));

        using var scope = host.CreateRequestScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext!.User = principal;
        return await scope.ServiceProvider.GetRequiredService<OwnPasswordChange>()
            .ChangeAsync(principal, IdentityTestHost.Password, NewPassword);
    }

    private async Task<string?> GetStampAsync(string userId)
    {
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.FindByIdAsync(userId))!.SecurityStamp;
    }

    private async Task<bool> CheckPasswordAsync(string userId, string password)
    {
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.CheckPasswordAsync((await users.FindByIdAsync(userId))!, password);
    }

    public void Dispose() => _host.Dispose();
}

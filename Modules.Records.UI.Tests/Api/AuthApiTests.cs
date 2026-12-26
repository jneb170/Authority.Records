using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>Signing in to the API: the web app's accounts, lockout and second factor, with no path around the second factor.</summary>
public sealed class AuthApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task PasswordThenAuthenticatorCode_SignsIn_WithASecureHttpOnlySameSiteCookie()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var password = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password });
        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        Assert.Equal("second-factor-required", await ApiClient.StatusOfAsync(password));
        Assert.DoesNotContain(SetCookies(password), c => c.StartsWith(global::Shared.Infrastructure.Identity.SessionCookies.Application + "=", StringComparison.Ordinal));

        // The password alone is not a session.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        await client.RefreshAntiforgeryTokenAsync();
        var code = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = Totp.Code(officer.AuthenticatorKey!) });
        Assert.Equal(HttpStatusCode.OK, code.StatusCode);
        Assert.Equal("signed-in", await ApiClient.StatusOfAsync(code));

        var session = Assert.Single(SetCookies(code), c => c.StartsWith(global::Shared.Infrastructure.Identity.SessionCookies.Application + "=", StringComparison.Ordinal)).ToLowerInvariant();
        Assert.Contains("; secure", session);
        Assert.Contains("; httponly", session);
        Assert.Contains("; samesite=lax", session);
        Assert.Contains("; path=/", session);
        Assert.DoesNotContain("domain=", session);

        var me = await (await client.GetAsync("/api/v1/auth/me")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(officer.UserId, me.GetProperty("userId").GetGuid());
        Assert.Equal(ApiTestHost.AgencyA, me.GetProperty("agencyId").GetGuid());
        Assert.Contains(me.GetProperty("permissions").EnumerateArray(), p => p.GetString() == Permissions.IncidentWrite);
        Assert.Equal([RoleNames.Officer], Strings(me, "roles"));
        Assert.Equal([RoleNames.DisplayName(RoleNames.Officer)], Strings(me, "roleNames"));
    }

    private static string?[] Strings(JsonElement json, string property) =>
        [.. json.GetProperty(property).EnumerateArray().Select(item => item.GetString())];

    private async Task<JsonElement> MeAsync(ApiClient client)
    {
        var response = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
    }

    [Fact]
    public async Task A_role_given_or_taken_counts_at_the_next_request_of_the_same_session()
    {
        // Roadmap 1.3R, R12: the session's cookie still says Officer; what it may do follows the account.
        var account = await host.CreateUserAsync(RoleNames.Officer);
        await host.CreateUserAsync(RoleNames.Admin); // the role is there to give
        using var client = await host.SignedInAsync(account);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/roles")).StatusCode);

        // Straight through Identity, which ends no session, unlike the role writer.
        await ChangeAsync(async (users, user) =>
        {
            Assert.True((await users.RemoveFromRoleAsync(user, RoleNames.Officer)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, RoleNames.Admin)).Succeeded);
        });
        var me = await MeAsync(client);
        Assert.Equal([RoleNames.Admin], Strings(me, "roles"));
        Assert.Contains(Permissions.AdminRoles, Strings(me, "permissions"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/roles")).StatusCode);
        // A jurisdiction-level power is never a role's in an agency, whoever holds Admin there.
        Assert.DoesNotContain(Strings(me, "permissions"), p => Permissions.IsJurisdictionLevel(p!));

        await ChangeAsync(async (users, user) => Assert.True((await users.RemoveFromRoleAsync(user, RoleNames.Admin)).Succeeded));
        me = await MeAsync(client);
        Assert.Empty(Strings(me, "roles"));
        Assert.Empty(Strings(me, "roleNames"));
        Assert.Empty(Strings(me, "permissions"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/roles")).StatusCode);

        async Task ChangeAsync(Func<UserManager<ApplicationUser>, ApplicationUser, Task> change)
        {
            using var scope = host.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await change(users, (await users.FindByIdAsync(account.UserId.ToString()))!);
        }
    }

    [Fact]
    public async Task A_role_is_shown_by_the_name_the_agency_gave_it_and_a_retired_one_not_at_all()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: "Naming Police", code: "NAM");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        // Elsewhere the same role keeps its usual name.
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));

        var renamed = await admin.PutAsync($"/api/v1/roles/{RoleNames.Records}", new { expectedVersion = 0, name = "Front desk" });
        Assert.True(renamed.IsSuccessStatusCode, await renamed.Content.ReadAsStringAsync());

        Assert.Equal(["Front desk"], Strings(await MeAsync(clerk), "roleNames"));
        Assert.Equal([RoleNames.Records], Strings(await MeAsync(clerk), "roles"));
        Assert.Equal([RoleNames.DisplayName(RoleNames.Records)], Strings(await MeAsync(other), "roleNames"));
    }

    [Fact]
    public async Task WrongCode_DoesNotSignIn()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();
        await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password });
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = "000000" == Totp.Code(officer.AuthenticatorKey!) ? "111111" : "000000" });

        Assert.Equal("sign-in-failed", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_code_that_signed_in_does_not_sign_in_again()
    {
        // Roadmap 1.5 PR 5a (D12): the second time from another browser, while the app still shows the code.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var first = await host.SignedInAsync(officer);
        using var second = host.NewClient();
        await second.RefreshAntiforgeryTokenAsync();
        await second.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password });
        await second.RefreshAntiforgeryTokenAsync();

        var used = await UsedCodeAsync(officer);
        var refused = await Problem.ReadAsync(await second.PostAsync("/api/v1/auth/sign-in/mfa", new { code = used }), HttpStatusCode.Unauthorized);

        Assert.Equal("sign-in-failed", Problem.Code(refused));
        Assert.Contains("Each code works once", refused.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal("Sign-in refused: the authenticator code, or a later one, had already been used.",
            Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.SecondFactorFailed).Message);
    }

    [Fact]
    public async Task Five_wrong_recovery_codes_lock_the_account()
    {
        // Roadmap 1.5 PR 5a: Identity counts a wrong authenticator code only (CJIS AC-7).
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();
        await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password });
        await client.RefreshAntiforgeryTokenAsync();

        for (var i = 0; i < 5; i++)
            await Problem.ReadAsync(await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = "WRONG-CODE0", useRecoveryCode = true }), HttpStatusCode.Unauthorized);

        Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.LockedOut);
        var locked = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
    }

    /// <summary>The code of the last step the account used, as the database holds it.</summary>
    private async Task<string> UsedCodeAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        var step = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking()
            .Where(u => u.Id == account.UserId.ToString()).Select(u => u.LastAuthenticatorStep).SingleAsync();
        return Totp.Code(account.AuthenticatorKey!, step!.Value);
    }

    [Fact]
    public async Task SecondFactorStep_WithoutThePasswordStep_IsRefused()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = Totp.Code(officer.AuthenticatorKey!) });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task AccountWithoutASecondFactor_IsRefused_AndGetsNoSession()
    {
        var unenrolled = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostAsync("/api/v1/auth/sign-in", new { email = unenrolled.Email, password = ApiTestHost.Password });

        Assert.Equal("mfa-required", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
        Assert.DoesNotContain(SetCookies(response), c => c.StartsWith(global::Shared.Infrastructure.Identity.SessionCookies.Application + "=", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/incidents")).StatusCode);
    }

    [Fact]
    public async Task WrongPassword_IsOneGenericRefusal()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var unenrolled = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var wrong = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = "Wrong-Pass-1!" });
        var wrongUnenrolled = await client.PostAsync("/api/v1/auth/sign-in", new { email = unenrolled.Email, password = "Wrong-Pass-1!" });
        var nobody = await client.PostAsync("/api/v1/auth/sign-in", new { email = "nobody@api-tests.example", password = "Wrong-Pass-1!" });

        var details = new List<string?>();
        foreach (var response in new[] { wrong, wrongUnenrolled, nobody })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.Unauthorized);
            Assert.Equal("sign-in-failed", Problem.Code(problem));
            details.Add(problem.GetProperty("detail").GetString());
        }
        Assert.Single(details.Distinct());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeactivatedAccount_WithTheRightPassword_GetsTheGenericRefusal(bool enrolled)
    {
        var deactivated = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: enrolled, active: false);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        var response = await client.PostAsync("/api/v1/auth/sign-in", new { email = deactivated.Email, password = ApiTestHost.Password });

        // Not "second-factor-required" or "mfa-required": either would confirm the account and its password.
        var problem = await Problem.ReadAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal("sign-in-failed", Problem.Code(problem));
    }

    [Fact]
    public async Task SignIn_NeedsTheAntiforgeryToken()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();

        var response = await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password });

        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task SignOut_EndsTheSession()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task DemoVisitor_SignsInWithoutASecondFactor_AsOnTheSignInPage()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        using var client = host.NewClient();

        var response = await client.SignInAsync(visitor);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await (await client.GetAsync("/api/v1/auth/me")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(me.GetProperty("isDemoUser").GetBoolean());
    }

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
}

/// <summary>A host with a low sign-in limit, so the rate limit can be met without slowing the other tests.</summary>
public sealed class RateLimitedApiTestHost : ApiTestHost
{
    public const int Limit = 3;
    protected override int SignInPermitLimit => Limit;
}

public sealed class SignInRateLimitTests(RateLimitedApiTestHost host) : IClassFixture<RateLimitedApiTestHost>
{
    [Fact]
    public async Task RepeatedSignInAttempts_From_OneAddress_Get429()
    {
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        for (var i = 0; i < RateLimitedApiTestHost.Limit; i++)
        {
            var attempt = await client.PostAsync("/api/v1/auth/sign-in", new { email = "nobody@api-tests.example", password = "Wrong-Pass-1!" });
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }

        var limited = await client.PostAsync("/api/v1/auth/sign-in", new { email = "nobody@api-tests.example", password = "Wrong-Pass-1!" });

        var problem = await Problem.ReadAsync(limited, HttpStatusCode.TooManyRequests);
        Assert.Equal("rate-limited", Problem.Code(problem));
        // Each limit answers in its own words (roadmap 1.14, A6): sign-in's are about signing in, a search's about searching.
        Assert.Equal("Too many sign-in attempts", problem.GetProperty("title").GetString());
        Assert.True(limited.Headers.RetryAfter is not null);
    }
}

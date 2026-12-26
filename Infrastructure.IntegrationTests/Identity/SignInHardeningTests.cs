using Modules.Records.Application.Abstractions.Audit;
using Infrastructure.IntegrationTests.TestInfrastructure;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Lockout (CJIS AC-7) and authenticator-app sign-in (CJIS IA-2(1)/(2)) through the production
/// Identity wiring, <see cref="DependencyInjection.AddRecordsIdentity"/>, over in-memory SQLite.
/// Sign-ins are captured by <see cref="RecordingAuthenticationService"/> so the issued principal
/// and the two-factor step's cookie can be inspected without a browser.
/// </summary>
public sealed class SignInHardeningTests : IDisposable
{
    private const string Password = "Amber-Harbor-Lantern-7";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly RecordingAuthenticationService _auth = new();

    public SignInHardeningTests() : this(null) { }

    private SignInHardeningTests(Action<SignInSecurityOptions>? configure, string? environment = null)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        // Sign-ins are audit rows (roadmap 1.4); SignInAuditTests checks them.
        services.AddSingleton<IAuditWriter>(new CapturingAuditWriter());
        if (configure is not null)
            services.Configure(configure);
        if (environment is not null)
            services.AddSingleton<IHostEnvironment>(new SignInHostSettingsTests.Environment(environment));
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task FiveWrongPasswords_LockTheAccount_UntilAnAdministratorReleasesIt()
    {
        await CreateUserAsync("officer@example.com");

        for (var i = 0; i < 4; i++)
            Assert.False((await PasswordSignInAsync("officer@example.com", "wrong")).IsLockedOut);

        Assert.True((await PasswordSignInAsync("officer@example.com", "wrong")).IsLockedOut);

        // Locked even with the right password.
        var result = await PasswordSignInAsync("officer@example.com", Password);
        Assert.False(result.Succeeded);
        Assert.True(result.IsLockedOut);

        var user = await FindAsync("officer@example.com");
        Assert.True(user.LockoutEnd > DateTimeOffset.UtcNow.AddYears(50));
    }

    [Fact]
    public async Task SuccessfulSignIn_ResetsTheFailedAttemptCount()
    {
        await CreateUserAsync("officer@example.com");

        for (var i = 0; i < 4; i++)
            await PasswordSignInAsync("officer@example.com", "wrong");
        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);

        for (var i = 0; i < 4; i++)
            await PasswordSignInAsync("officer@example.com", "wrong");
        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);
    }

    [Fact]
    public async Task LockoutLimitAndDuration_FollowConfiguration_InDevelopment()
    {
        using var configured = new SignInHardeningTests(o => { o.MaxFailedAccessAttempts = 3; o.LockoutMinutes = 30; }, Environments.Development);
        await configured.CreateUserAsync("officer@example.com");

        await configured.PasswordSignInAsync("officer@example.com", "wrong");
        await configured.PasswordSignInAsync("officer@example.com", "wrong");
        Assert.True((await configured.PasswordSignInAsync("officer@example.com", "wrong")).IsLockedOut);

        var user = await configured.FindAsync("officer@example.com");
        Assert.InRange(user.LockoutEnd!.Value, DateTimeOffset.UtcNow.AddMinutes(29), DateTimeOffset.UtcNow.AddMinutes(31));
    }

    /// <summary>Roadmap 1.5 PR 7a (D18): a server's own settings may be stricter than CJIS AC-7, not looser.</summary>
    [Fact]
    public async Task LockoutLooserThanThePolicy_IsIgnored_InProduction()
    {
        using var configured = new SignInHardeningTests(o => { o.MaxFailedAccessAttempts = 20; o.LockoutMinutes = 1; }, Environments.Production);
        await configured.CreateUserAsync("officer@example.com");

        for (var i = 0; i < 4; i++)
            Assert.False((await configured.PasswordSignInAsync("officer@example.com", "wrong")).IsLockedOut);
        Assert.True((await configured.PasswordSignInAsync("officer@example.com", "wrong")).IsLockedOut);

        var user = await configured.FindAsync("officer@example.com");
        Assert.True(user.LockoutEnd > DateTimeOffset.UtcNow.AddYears(50));
    }

    [Fact]
    public async Task Unlocking_LetsTheUserSignInAgain()
    {
        await CreateUserAsync("officer@example.com");
        for (var i = 0; i < 5; i++)
            await PasswordSignInAsync("officer@example.com", "wrong");

        // Same steps as UserManagementService.UnlockAsync.
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("officer@example.com"))!;
            await users.SetLockoutEndDateAsync(user, null);
            await users.ResetAccessFailedCountAsync(user);
        }

        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);
    }

    [Fact]
    public async Task PasswordOnlySignIn_IsNotMarkedMultiFactor()
    {
        await CreateUserAsync("officer@example.com");

        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);

        Assert.False(SignInSecurityOptions.IsMultiFactorSession(_auth.Principal(IdentityConstants.ApplicationScheme)));
    }

    [Fact]
    public async Task EnrolledUser_NeedsAuthenticatorCode_AndTheSessionIsMarkedMultiFactor()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");

        var first = await PasswordSignInAsync("officer@example.com", Password);
        Assert.True(first.RequiresTwoFactor);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));

        var second = await AuthenticatorSignInAsync(Totp.Next(key));

        Assert.True(second.Succeeded);
        Assert.True(SignInSecurityOptions.IsMultiFactorSession(_auth.Principal(IdentityConstants.ApplicationScheme)));
    }

    [Fact]
    public async Task RecoveryCode_SignsIn_Once()
    {
        await CreateUserAsync("officer@example.com");
        await EnrollAsync("officer@example.com");
        string code;
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            code = (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByEmailAsync("officer@example.com"))!, 10))!.First();
        }

        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).RequiresTwoFactor);
        Assert.True((await RecoveryCodeSignInAsync(code)).Succeeded);
        Assert.True(SignInSecurityOptions.IsMultiFactorSession(_auth.Principal(IdentityConstants.ApplicationScheme)));

        _auth.Clear();
        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).RequiresTwoFactor);
        Assert.False((await RecoveryCodeSignInAsync(code)).Succeeded);
    }

    [Fact]
    public async Task FiveWrongAuthenticatorCodes_LockTheAccount()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");
        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).RequiresTwoFactor);

        var wrong = Totp.Code(key) == "000000" ? "111111" : "000000";
        SignInResult last = SignInResult.Failed;
        for (var i = 0; i < 5; i++)
            last = await AuthenticatorSignInAsync(wrong);

        Assert.True(last.IsLockedOut);
        Assert.False((await AuthenticatorSignInAsync(Totp.Next(key))).Succeeded);
    }

    [Fact]
    public async Task MultiFactorMarker_SurvivesSecurityStampRevalidation()
    {
        var user = await CreateUserAsync("officer@example.com");
        using var scope = CreateRequestScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var principal = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(user.Id))!);
        principal.Identities.First().AddClaim(new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue));

        var revalidated = await RevalidateCookieAsync(scope, principal);

        Assert.NotNull(revalidated);
        Assert.True(SignInSecurityOptions.IsMultiFactorSession(revalidated));
    }

    [Fact]
    public async Task ResettingTheAuthenticator_EndsExistingSessions_AndTurnsOffTheSecondFactor()
    {
        var user = await CreateUserAsync("officer@example.com");
        await EnrollAsync("officer@example.com");

        ClaimsPrincipal principal;
        using (var scope = CreateRequestScope())
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            principal = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(user.Id))!);
        }

        // Same steps as UserManagementService.ResetMfaAsync.
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var stored = (await users.FindByIdAsync(user.Id))!;
            Assert.True((await users.SetTwoFactorEnabledAsync(stored, false)).Succeeded);
            Assert.True((await users.ResetAuthenticatorKeyAsync(stored)).Succeeded);
        }

        using (var scope = CreateRequestScope())
            Assert.Null(await RevalidateCookieAsync(scope, principal));

        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<ApplicationUser> CreateUserAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Test",
            LastName = "User",
            IsActive = true,
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
        };
        var result = await users.CreateAsync(user, Password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
        return user;
    }

    private async Task<ApplicationUser> FindAsync(string email)
    {
        using var scope = _provider.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
    }

    /// <summary>The steps Pages/Account/Mfa takes: a key, a verified code, two-factor on.</summary>
    private async Task<string> EnrollAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        await users.ResetAuthenticatorKeyAsync(user);
        var key = (await users.GetAuthenticatorKeyAsync(user))!;

        Assert.True(await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, Totp.Next(key)));
        await users.SetTwoFactorEnabledAsync(user, true);
        return key;
    }

    private async Task<SignInResult> PasswordSignInAsync(string email, string password)
    {
        using var scope = CreateRequestScope();
        return await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
            .PasswordSignInAsync(email, password, isPersistent: false, lockoutOnFailure: true);
    }

    private async Task<SignInResult> AuthenticatorSignInAsync(string code)
    {
        using var scope = CreateRequestScope();
        return await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
            .TwoFactorAuthenticatorSignInAsync(code, isPersistent: false, rememberClient: false);
    }

    private async Task<SignInResult> RecoveryCodeSignInAsync(string code)
    {
        using var scope = CreateRequestScope();
        return await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
            .TwoFactorRecoveryCodeSignInAsync(code);
    }

    /// <summary>Runs the application cookie's OnValidatePrincipal on a ticket due for re-validation.</summary>
    private static async Task<ClaimsPrincipal?> RevalidateCookieAsync(IServiceScope scope, ClaimsPrincipal principal)
    {
        var httpContext = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext!;
        var scheme = await scope.ServiceProvider.GetRequiredService<IAuthenticationSchemeProvider>()
            .GetSchemeAsync(IdentityConstants.ApplicationScheme);
        var cookieOptions = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);

        var issued = DateTimeOffset.UtcNow - ActiveUserSecurityStampValidator.ValidationInterval - TimeSpan.FromSeconds(1);
        var properties = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddHours(8) };
        var ticket = new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme);

        var context = new CookieValidatePrincipalContext(httpContext, scheme!, cookieOptions, ticket);
        await cookieOptions.Events.ValidatePrincipal(context);
        return context.Principal;
    }

    private IServiceScope CreateRequestScope()
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        return scope;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>Keeps the last ticket signed in per scheme, standing in for the browser's cookies.</summary>
    private sealed class RecordingAuthenticationService : IAuthenticationService
    {
        private readonly Dictionary<string, AuthenticationTicket> _tickets = [];

        public ClaimsPrincipal? Principal(string scheme) => _tickets.GetValueOrDefault(scheme)?.Principal;

        public void Clear() => _tickets.Clear();

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
            => Task.FromResult(scheme is not null && _tickets.TryGetValue(scheme, out var ticket)
                ? AuthenticateResult.Success(ticket)
                : AuthenticateResult.NoResult());

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            _tickets[scheme!] = new AuthenticationTicket(principal, properties, scheme!);
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            _tickets.Remove(scheme!);
            return Task.CompletedTask;
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }
}

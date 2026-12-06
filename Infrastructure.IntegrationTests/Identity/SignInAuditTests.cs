using Shared.Infrastructure.Audit.Integrity;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.4 (D13, D16, CJIS AU-2 c (1), AU-3(1)) through the production Identity wiring: every sign-in outcome is an
/// Authentication row in the account's agency, each new session carries a session id that its rows and its cookie
/// share, and a session is issued only once its row is written.
/// </summary>
public sealed class SignInAuditTests : IDisposable
{
    private const string Password = "Passw0rd!";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly RecordingAuthentication _auth = new();
    private readonly CapturingAuditWriter _audit = new();

    public SignInAuditTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        // The keyed tokenizer, as AddInfrastructure registers it (roadmap 1.4 PR 5b).
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddAuditIdentifierTokens();
        services.AddSingleton<IAuditWriter>(_audit);
        services.Replace(ServiceDescriptor.Singleton<IAuthenticationService>(_auth));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_wrong_password_is_a_refusal_in_the_accounts_agency()
    {
        var user = await CreateUserAsync("officer@example.com");

        Assert.False((await PasswordSignInAsync("officer@example.com", "wrong")).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuditCategories.Authentication, row.Category);
        Assert.Equal(AuthenticationActions.SignInFailed, row.ActionType);
        Assert.Equal("CheckPasswordSignIn", row.EventType);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal("Warning", row.Severity);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Equal(user.JurisdictionId, row.JurisdictionId);
        Assert.Null(row.SessionId);
        Assert.Equal("Sign-in refused: wrong password.", row.Message);
        Assert.Equal("{}", row.Payload);
    }

    [Fact]
    public async Task The_attempt_that_locks_the_account_says_so_and_later_ones_say_it_is_locked()
    {
        await CreateUserAsync("officer@example.com");
        for (var i = 0; i < 5; i++)
            await PasswordSignInAsync("officer@example.com", "wrong");

        // The right password, refused because the account is locked.
        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).IsLockedOut);

        var rows = _audit.Entries;
        Assert.Equal(6, rows.Count);
        Assert.All(rows.Take(4), r => Assert.Equal(AuthenticationActions.SignInFailed, r.ActionType));
        Assert.Equal(AuthenticationActions.LockedOut, rows[4].ActionType);
        Assert.Equal("Sign-in refused: wrong password, and the account is now locked out.", rows[4].Message);
        Assert.Equal(AuthenticationActions.LockedOut, rows[5].ActionType);
        Assert.Equal("Sign-in refused: the account is locked out.", rows[5].Message);
    }

    [Fact]
    public async Task A_user_name_no_account_has_is_recorded_without_an_account_or_agency_or_the_name()
    {
        await CreateUserAsync("officer@example.com");

        Assert.False((await PasswordSignInAsync("nobody@Example.com", Password)).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SignInFailed, row.ActionType);
        Assert.Equal("PasswordSignIn", row.EventType);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Null(row.UserId);
        Assert.Null(row.AgencyId);
        Assert.Null(row.JurisdictionId);
        Assert.Equal("Sign-in refused: no account has that user name.", row.Message);
        // The name is its token, made with the user-name key that no lookup holds; only an e-mail domain is kept as it is.
        Assert.DoesNotContain("nobody", row.Payload);
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        var token = payload.GetProperty("attemptedUserName").GetString();
        Assert.True(AuditIdentifierTokens.IsToken(token));
        var userNameKey = _provider.GetRequiredService<AuditUserNameKeyRing>().Current();
        Assert.Equal(AuditIdentifierTokens.KeyTag(userNameKey.Id), AuditIdentifierTokens.KeyTagOf(token));
        Assert.Equal(AuditTokens.Make(userNameKey, AuditIdentifier.UserName, "nobody@example.com"), token);
        Assert.Equal("example.com", payload.GetProperty("attemptedDomain").GetString());
    }

    [Fact]
    public async Task A_name_that_cannot_be_tokenized_is_recorded_as_provided_and_never_logged()
    {
        // 1.4 PR 5b: the keyed tokenizer throws when it has no key. The refusal is still recorded, the name only as
        // "provided", and the log names the error's type, never the name.
        var log = new CapturingLogger();
        var recorder = new SignInAuditRecorder(_audit, SystemAuditOrigin.Instance, _provider.GetRequiredService<IServiceScopeFactory>(),
            new ThrowingTokenizer(), log);

        await recorder.RecordAnonymousAsync(AuthenticationActions.SignInFailed, "PasswordSignIn",
            "Sign-in refused: no account has that user name.", "Tr0ub4dor&3@nowhere.example");

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Equal(Modules.Records.Application.Common.Audit.AuditCriteria.Provided,
            JsonDocument.Parse(row.Payload).RootElement.GetProperty("attemptedUserName").GetString());
        Assert.DoesNotContain("Tr0ub4dor", row.Payload);
        var line = Assert.Single(log.Lines);
        Assert.Contains(nameof(InvalidOperationException), line);
        Assert.DoesNotContain("Tr0ub4dor", line, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ThrowingTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) =>
            throw new InvalidOperationException("No key " + value);
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger<SignInAuditRecorder>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
    }

    [Fact]
    public async Task A_domain_no_account_uses_is_not_kept_either()
    {
        await CreateUserAsync("officer@example.com");

        // A password with an @ in it, typed in the wrong box, reads as an address at a domain nobody here uses.
        Assert.False((await PasswordSignInAsync("Tr0ub4dor@Horse.Staple", Password)).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.DoesNotContain("horse", row.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(row.Payload).RootElement.GetProperty("attemptedDomain").ValueKind);
    }

    [Theory]
    [InlineData("Summer@2026!")]
    [InlineData("P@ssw0rd!")]
    [InlineData("correct horse battery staple")]
    public async Task A_password_typed_as_the_user_name_is_not_kept(string typed)
    {
        Assert.False((await PasswordSignInAsync(typed, Password)).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.DoesNotContain(typed, row.Payload);
        Assert.DoesNotContain(typed.Split('@')[^1], row.Payload);
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(row.Payload).RootElement.GetProperty("attemptedDomain").ValueKind);
    }

    [Fact]
    public async Task A_deactivated_account_is_recorded_as_not_allowed()
    {
        var user = await CreateUserAsync("officer@example.com");
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var stored = (await users.FindByIdAsync(user.Id))!;
            stored.IsActive = false;
            await users.UpdateAsync(stored);
        }

        Assert.False((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.NotAllowed, row.ActionType);
        Assert.Equal("Sign-in refused: the account may not sign in (deactivated).", row.Message);
    }

    [Fact]
    public async Task A_sign_in_issues_a_session_id_that_its_row_and_its_cookie_share()
    {
        var user = await CreateUserAsync("officer@example.com");

        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SignIn, row.ActionType);
        Assert.Equal("SignInWithClaims", row.EventType);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal("Information", row.Severity);
        Assert.Equal("Signed in with a password.", row.Message);
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Matches("^[0-9a-f]{32}$", row.SessionId!);
        Assert.Equal(row.SessionId, SessionOf(_auth.Principal(IdentityConstants.ApplicationScheme)));
    }

    [Fact]
    public async Task Each_sign_in_is_a_new_session()
    {
        await CreateUserAsync("officer@example.com");

        await PasswordSignInAsync("officer@example.com", Password);
        await PasswordSignInAsync("officer@example.com", Password);

        var sessions = _audit.Entries.Select(r => r.SessionId).ToList();
        Assert.Equal(2, sessions.Distinct().Count());
    }

    [Fact]
    public async Task A_second_factor_is_recorded_at_each_step_and_the_session_says_how_it_began()
    {
        await CreateUserAsync("officer@example.com");
        var key = await EnrollAsync("officer@example.com");

        Assert.True((await PasswordSignInAsync("officer@example.com", Password)).RequiresTwoFactor);
        var wrong = Totp.Code(key) == "000000" ? "111111" : "000000";
        Assert.False((await WithRequestAsync(s => s.TwoFactorAuthenticatorSignInAsync(wrong, false, false))).Succeeded);
        Assert.True((await WithRequestAsync(s => s.TwoFactorAuthenticatorSignInAsync(Totp.Code(key), false, false))).Succeeded);

        var rows = _audit.Entries;
        Assert.Equal(
            [AuthenticationActions.SecondFactorRequired, AuthenticationActions.SecondFactorFailed, AuthenticationActions.SignIn],
            rows.Select(r => r.ActionType));
        Assert.Null(rows[0].SessionId);
        Assert.Equal(AuditOutcomes.Succeeded, rows[0].Outcome);
        Assert.Equal("Password accepted; a second factor is required.", rows[0].Message);
        Assert.Equal("TwoFactorAuthenticatorSignIn", rows[1].EventType);
        Assert.Equal("Sign-in refused: the authenticator code was wrong.", rows[1].Message);
        Assert.Equal("Signed in with a password and an authenticator code.", rows[2].Message);
        Assert.Equal(rows[2].SessionId, SessionOf(_auth.Principal(IdentityConstants.ApplicationScheme)));
    }

    [Fact]
    public async Task A_recovery_code_sign_in_says_so()
    {
        await CreateUserAsync("officer@example.com");
        await EnrollAsync("officer@example.com");
        string code;
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            code = (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByEmailAsync("officer@example.com"))!, 1))!.Single();
        }

        await PasswordSignInAsync("officer@example.com", Password);
        Assert.True((await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(code))).Succeeded);

        Assert.Equal("Signed in with a password and a recovery code.", _audit.Entries[^1].Message);
    }

    [Fact]
    public async Task A_recovery_code_whose_session_row_cannot_be_written_is_given_back()
    {
        await CreateUserAsync("officer@example.com");
        await EnrollAsync("officer@example.com");
        string code;
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            code = (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByEmailAsync("officer@example.com"))!, 1))!.Single();
        }

        await PasswordSignInAsync("officer@example.com", Password);
        _audit.Fail = e => e.ActionType == AuthenticationActions.SignIn ? new InvalidOperationException("database is locked") : null;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(code)));
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));

        // The last code still works once the audit log can be written again.
        _audit.Fail = null;
        await PasswordSignInAsync("officer@example.com", Password);
        Assert.True((await WithRequestAsync(s => s.TwoFactorRecoveryCodeSignInAsync(code))).Succeeded);
    }

    [Fact]
    public async Task A_session_issued_again_says_when_it_gained_a_second_factor()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;

        // What Pages/Account/Mfa does once an authenticator is enrolled.
        using (var scope = CreateRequestScope(signedIn))
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            await signIn.SignInWithClaimsAsync((await signIn.UserManager.FindByIdAsync(user.Id))!, isPersistent: false,
                [new Claim(SignInSecurityOptions.AmrClaimType, SignInSecurityOptions.MfaAmrValue)]);
        }

        var row = _audit.Entries[^1];
        Assert.Equal(AuthenticationActions.SessionReissued, row.ActionType);
        Assert.Equal("Session issued again for the same sign-in, now with a second factor.", row.Message);
    }

    [Fact]
    public async Task A_second_step_whose_first_step_expired_is_recorded_without_an_account()
    {
        Assert.False((await WithRequestAsync(s => s.TwoFactorAuthenticatorSignInAsync("123456", false, false))).Succeeded);

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(AuthenticationActions.SecondFactorFailed, row.ActionType);
        Assert.Null(row.UserId);
        Assert.Equal("Sign-in refused: the second step came after the first had expired.", row.Message);
    }

    [Fact]
    public async Task The_same_users_cookie_issued_again_keeps_its_session()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;

        // A refresh of the same user's cookie (Pages/Account/Mfa refreshes after a change): issued for the user it names.
        using (var scope = CreateRequestScope(signedIn))
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            await signIn.RefreshSignInAsync((await signIn.UserManager.FindByIdAsync(user.Id))!);
        }

        var rows = _audit.Entries;
        Assert.Equal(AuthenticationActions.SessionReissued, rows[^1].ActionType);
        Assert.Equal(rows[0].SessionId, rows[^1].SessionId);
        Assert.Equal(rows[0].SessionId, SessionOf(_auth.Principal(IdentityConstants.ApplicationScheme)));
    }

    [Fact]
    public async Task A_sign_out_is_recorded_with_its_session()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;

        using (var scope = CreateRequestScope(signedIn))
            await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>().SignOutAsync();

        var row = _audit.Entries[^1];
        Assert.Equal(AuthenticationActions.SignOut, row.ActionType);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
        Assert.Equal(user.AgencyId, row.AgencyId);
        Assert.Equal(SessionOf(signedIn), row.SessionId);
        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));
    }

    [Fact]
    public async Task A_session_the_server_ends_is_not_recorded_as_the_users_sign_out()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;

        // What Pages/Account/Mfa does for a session that never presented the account's second factor.
        using (var scope = CreateRequestScope(signedIn))
        using (AuditingSignInManager.EndingSession("the account's second factor was not presented in this session"))
            await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>().SignOutAsync();

        var row = _audit.Entries[^1];
        Assert.Equal(AuthenticationActions.SessionRevoked, row.ActionType);
        Assert.Equal("Session ended by the server: the account's second factor was not presented in this session.", row.Message);
        Assert.Equal(SessionOf(signedIn), row.SessionId);
    }

    [Fact]
    public async Task A_session_whose_security_stamp_changed_is_recorded_as_revoked()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(user.Id))!);
        }

        using (var scope = CreateRequestScope())
            Assert.Null(await RevalidateCookieAsync(scope, signedIn));

        var row = _audit.Entries[^1];
        Assert.Equal(AuthenticationActions.SessionRevoked, row.ActionType);
        Assert.Equal("SecurityStampValidation", row.EventType);
        Assert.Equal("Warning", row.Severity);
        Assert.Equal(SessionOf(signedIn), row.SessionId);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
    }

    [Fact]
    public async Task A_revoked_session_sent_again_and_again_is_recorded_once()
    {
        var user = await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(user.Id))!);
        }

        // A client that ignores the cookie's deletion and keeps sending it.
        for (var i = 0; i < 3; i++)
        {
            using var scope = CreateRequestScope();
            Assert.Null(await RevalidateCookieAsync(scope, signedIn));
        }

        Assert.Single(_audit.Entries, r => r.ActionType == AuthenticationActions.SessionRevoked);
    }

    [Fact]
    public async Task A_session_from_before_session_ids_gets_one_at_its_next_re_check()
    {
        var user = await CreateUserAsync("officer@example.com");
        ClaimsPrincipal old;
        using (var scope = CreateRequestScope())
        {
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            old = await signIn.CreateUserPrincipalAsync((await signIn.UserManager.FindByIdAsync(user.Id))!);
        }
        Assert.Null(SessionOf(old));

        using var check = CreateRequestScope();
        var revalidated = await RevalidateCookieAsync(check, old);

        Assert.Matches("^[0-9a-f]{32}$", SessionOf(revalidated)!);
    }

    [Fact]
    public async Task Each_demo_sign_in_is_a_new_session_even_in_a_browser_already_signed_in_to_it()
    {
        var user = await CreateUserAsync("demo@example.com");
        async Task DemoSignInAsync(ClaimsPrincipal? current)
        {
            using var scope = CreateRequestScope(current);
            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            await signIn.SignInAsync((await signIn.UserManager.FindByIdAsync(user.Id))!, new AuthenticationProperties(),
                AuditingSignInManager.DemoAuthenticationMethod);
        }

        await DemoSignInAsync(null);
        await DemoSignInAsync(_auth.Principal(IdentityConstants.ApplicationScheme));

        var rows = _audit.Entries;
        Assert.Equal([AuthenticationActions.SignIn, AuthenticationActions.SignIn], rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal("Signed in to the demo without a password.", r.Message));
        Assert.NotEqual(rows[0].SessionId, rows[1].SessionId);
    }

    [Fact]
    public async Task A_security_stamp_re_check_keeps_the_session_id()
    {
        await CreateUserAsync("officer@example.com");
        await PasswordSignInAsync("officer@example.com", Password);
        var signedIn = _auth.Principal(IdentityConstants.ApplicationScheme)!;

        using var scope = CreateRequestScope();
        var revalidated = await RevalidateCookieAsync(scope, signedIn);

        Assert.NotNull(revalidated);
        Assert.Equal(SessionOf(signedIn), SessionOf(revalidated));
    }

    [Fact]
    public async Task A_sign_in_whose_row_cannot_be_written_issues_no_session()
    {
        await CreateUserAsync("officer@example.com");
        _audit.Fail = e => e.ActionType == AuthenticationActions.SignIn ? new InvalidOperationException("database is locked") : null;

        await Assert.ThrowsAsync<AuditUnavailableException>(() => PasswordSignInAsync("officer@example.com", Password));

        Assert.Null(_auth.Principal(IdentityConstants.ApplicationScheme));
    }

    [Fact]
    public async Task A_refusal_whose_row_cannot_be_written_is_still_a_refusal()
    {
        await CreateUserAsync("officer@example.com");
        _audit.Fail = _ => new InvalidOperationException("database is locked");

        var result = await PasswordSignInAsync("officer@example.com", "wrong");

        Assert.False(result.Succeeded);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task A_super_account_signs_in_with_no_agency()
    {
        var user = await CreateUserAsync("super@example.com", RoleNames.Super);

        await PasswordSignInAsync("super@example.com", Password);

        var row = Assert.Single(_audit.Entries);
        Assert.Equal(Guid.Parse(user.Id), row.UserId);
        Assert.Null(row.AgencyId);
        Assert.Null(row.JurisdictionId);
    }

    // ---------------------------------------------------------------------------------------------

    private static string? SessionOf(ClaimsPrincipal? principal) => principal?.FindFirst(AuditClaims.SessionId)?.Value;

    private async Task<ApplicationUser> CreateUserAsync(string email, string? role = null)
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
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        if (role is not null)
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }
        return user;
    }

    /// <summary>The steps Pages/Account/Mfa takes: a key, a verified code, two-factor on.</summary>
    private async Task<string> EnrollAsync(string email)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        await users.ResetAuthenticatorKeyAsync(user);
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        Assert.True(await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, Totp.Code(key)));
        await users.SetTwoFactorEnabledAsync(user, true);
        return key;
    }

    private Task<SignInResult> PasswordSignInAsync(string email, string password) =>
        WithRequestAsync(s => s.PasswordSignInAsync(email, password, isPersistent: false, lockoutOnFailure: true));

    private async Task<T> WithRequestAsync<T>(Func<SignInManager<ApplicationUser>, Task<T>> act)
    {
        using var scope = CreateRequestScope();
        return await act(scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>());
    }

    private IServiceScope CreateRequestScope(ClaimsPrincipal? user = null)
    {
        var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext =
            new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) };
        return scope;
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
        var context = new CookieValidatePrincipalContext(
            httpContext, scheme!, cookieOptions, new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme));
        await cookieOptions.Events.ValidatePrincipal(context);
        return context.Principal;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>Keeps the last ticket signed in per scheme, standing in for the browser's cookies.</summary>
    private sealed class RecordingAuthentication : IAuthenticationService
    {
        private readonly Dictionary<string, AuthenticationTicket> _tickets = [];

        public ClaimsPrincipal? Principal(string scheme) => _tickets.GetValueOrDefault(scheme)?.Principal;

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

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using Codes = Shared.Infrastructure.Identity.RecordsPasswordValidator.Codes;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// The password rules where a password is set (roadmap 1.5 PR 6a): an account's creation, a reset and the user's own change
/// each refuse a listed password and record why; the minimum is the primary agency's setting (D8), not a member agency's;
/// and the optional Pwned Passwords range check (D13), with a fake API, whose outage leaves the bundled check.
/// </summary>
public sealed class PasswordRulesTests : IDisposable
{
    private const string Good = "quiet harbor lantern";

    private static readonly Guid Jurisdiction = Guid.NewGuid();

    private readonly SqliteConnection _auth;
    private readonly SqliteConnection _app;
    private readonly ServiceProvider _provider;
    private readonly CapturingAuditWriter _audit = new();
    private readonly FakeRangeApi _api = new();
    private readonly CapturedWarnings _warnings = new();
    private readonly Guid _agencyA;
    private readonly Guid _agencyB;

    public PasswordRulesTests() : this(null) { }

    private PasswordRulesTests(string? rangeCheck)
    {
        _auth = new SqliteConnection("DataSource=:memory:");
        _auth.Open();
        _app = new SqliteConnection("DataSource=:memory:");
        _app.Open();

        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(_warnings));
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddScoped<AccountAuditInterceptor>();
        services.AddDbContext<AuthDbContext>((sp, o) => o.UseSqlite(_auth).AddInterceptors(sp.GetRequiredService<AccountAuditInterceptor>()));
        services.AddSingleton<ITenantProvider>(new TestTenantProvider(Jurisdiction));
        services.AddSingleton<IDomainEventDispatcher, TestDomainEventDispatcher>();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_app));
        services.AddRecordsIdentity();
        // Authentication:PasswordRangeCheck, as the host binds it.
        services.Configure<SignInSecurityOptions>(o => o.PasswordRangeCheck = rangeCheck);
        // As AddInfrastructure replaces them: the agencies' settings.
        services.Replace(ServiceDescriptor.Singleton<IAccountRules, AgencyAccountRules>());
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddHttpClient(PwnedPasswordsRangeCheck.ClientName).ConfigurePrimaryHttpMessageHandler(() => _api);
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        auth.Database.EnsureCreated();
        var a = Agency.CreateWithId(Guid.NewGuid(), Jurisdiction, "Riverton Police Department", "RVPD");
        var b = Agency.CreateWithId(Guid.NewGuid(), Jurisdiction, "Lake County Sheriff", "LCSO");
        auth.Agencies.AddRange(a, b);
        auth.SaveChanges();
        (_agencyA, _agencyB) = (a.Id, b.Id);
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        _audit.Clear();
    }

    [Fact]
    public async Task Creating_resetting_and_changing_each_refuse_a_listed_password_and_the_account_row_says_why()
    {
        // Creation: nothing is saved.
        var refused = await CreateAsync("officer@example.com", _agencyA, "passwordpassword");
        Assert.Equal(Codes.Listed, Assert.Single(refused.Errors).Code);
        await WithUsersAsync(async users => Assert.Null(await users.FindByEmailAsync("officer@example.com")));

        Assert.True((await CreateAsync("officer@example.com", _agencyA, Good)).Succeeded);
        _audit.Clear();

        // An administrator's reset.
        await WithUsersAsync(async users =>
        {
            var user = (await users.FindByEmailAsync("officer@example.com"))!;
            var token = await users.GeneratePasswordResetTokenAsync(user);
            Assert.Equal(Codes.Listed, Assert.Single((await users.ResetPasswordAsync(user, token, "ILoveMyFamily")).Errors).Code);
        });

        // The user's own change.
        await WithUsersAsync(async users =>
        {
            var user = (await users.FindByEmailAsync("officer@example.com"))!;
            Assert.Equal(Codes.Listed, Assert.Single((await users.ChangePasswordAsync(user, Good, "passwordpassword")).Errors).Code);
            Assert.True(await users.CheckPasswordAsync(user, Good));
        });

        var rows = _audit.Entries.Where(e => e.Category == AuditCategories.Account).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(AccountActions.PasswordChangeFailed, row.ActionType);
            Assert.Equal([Codes.Listed], JsonDocument.Parse(row.Payload!).RootElement.GetProperty("Errors").EnumerateArray().Select(e => e.GetString()));
            Assert.DoesNotContain("password", row.Payload!.Replace("Password", string.Empty), StringComparison.Ordinal);
            Assert.DoesNotContain("ILoveMyFamily", row.Payload, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(rows, r => r.Message == $"Password reset refused ({Codes.Listed}).");
        Assert.Contains(rows, r => r.Message == $"Password change refused ({Codes.Listed}).");
    }

    [Fact]
    public async Task The_minimum_is_the_primary_agencys_not_a_member_agencys()
    {
        await SetMinimumAsync(_agencyA, "16");
        await SetMinimumAsync(_agencyB, "8");

        // Each account holds both agencies before its password is reset, so the strictest or the loosest of the account's
        // agencies would decide differently from its primary agency's.
        var primaryA = await CreateWithAgenciesAsync("primary-a@example.com", _agencyA, _agencyB);
        var primaryB = await CreateWithAgenciesAsync("primary-b@example.com", _agencyB, _agencyA);

        // Primary agency A: A's 16, not B's 8.
        var shortForA = await ResetAsync(primaryA, "harbor lantern"); // 14
        Assert.Contains("at least 16 characters", Assert.Single(shortForA.Errors, e => e.Code == Codes.TooShort).Description);
        Assert.True((await ResetAsync(primaryA, "harbor lantern 9")).Succeeded); // 16

        // Primary agency B: B's 8, not A's 16.
        Assert.True((await ResetAsync(primaryB, "quietbay9")).Succeeded);

        // An account in no agency (Super) gets the default of 12.
        var super = await CreateAsync("someone@example.com", Guid.Empty, "quiet bay 9"); // 11
        Assert.Contains("at least 12 characters", Assert.Single(super.Errors, e => e.Code == Codes.TooShort).Description);
    }

    [Fact]
    public async Task A_stored_minimum_outside_its_bounds_is_not_used_and_a_change_applies_after_the_cache()
    {
        await SetMinimumAsync(_agencyA, "4");
        var clock = new MovableClock(new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero));
        var rules = new AgencyAccountRules(_provider.GetRequiredService<IServiceScopeFactory>(), clock);
        Assert.Equal(ConfigurationKeys.DefaultPasswordMinimumLength, await rules.PasswordMinimumLengthAsync(_agencyA));

        await SetMinimumAsync(_agencyA, "20");
        Assert.Equal(ConfigurationKeys.DefaultPasswordMinimumLength, await rules.PasswordMinimumLengthAsync(_agencyA));
        clock.Now += AgencyAccountRules.CacheLifetime;
        Assert.Equal(20, await rules.PasswordMinimumLengthAsync(_agencyA));
        Assert.Equal(ConfigurationKeys.DefaultPasswordMinimumLength, await rules.PasswordMinimumLengthAsync(_agencyB));
    }

    [Fact]
    public async Task The_range_check_is_off_by_default_and_asks_nothing()
    {
        Assert.True((await CreateAsync("officer@example.com", _agencyA, Good)).Succeeded);
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task When_on_it_sends_five_hex_characters_asks_for_padding_and_refuses_a_breached_password()
    {
        using var host = new PasswordRulesTests(SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        var (prefix, suffix) = Sha1(Good);
        host._api.Answer = _ => Ok($"{Padding(1)}\r\n{suffix}:42\r\n{Padding(2)}");

        var result = await host.CreateAsync("officer@example.com", host._agencyA, Good);

        Assert.Equal(Codes.Breached, Assert.Single(result.Errors).Code);
        var request = Assert.Single(host._api.Requests);
        Assert.Equal(new Uri(PwnedPasswordsRangeCheck.Endpoint, prefix), request.Uri);
        Assert.Equal(5, request.Uri.Segments[^1].Length);
        Assert.Equal("true", request.Padding);
        Assert.DoesNotContain(suffix, request.Uri.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("harbor", request.Uri.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_padding_line_or_another_suffix_is_not_a_breach()
    {
        using var host = new PasswordRulesTests(SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        var (_, suffix) = Sha1(Good);
        host._api.Answer = _ => Ok($"{suffix}:0\n{Padding(3)}");

        Assert.True((await host.CreateAsync("officer@example.com", host._agencyA, Good)).Succeeded);
        Assert.Single(host._api.Requests);
    }

    [Fact]
    public async Task A_password_another_rule_refuses_is_never_sent()
    {
        using var host = new PasswordRulesTests(SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        host._api.Answer = _ => Ok(string.Empty);

        Assert.Equal(Codes.Listed, Assert.Single((await host.CreateAsync("officer@example.com", host._agencyA, "passwordpassword")).Errors).Code);
        Assert.Empty(host._api.Requests);
    }

    [Theory]
    [InlineData("<html><body>Blocked by the proxy</body></html>")]
    [InlineData("")]
    public async Task A_success_that_is_not_a_range_answer_is_an_outage_not_a_clean_password(string body)
    {
        using var host = new PasswordRulesTests(SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        host._api.Answer = _ => Ok(body);

        Assert.True((await host.CreateAsync("officer@example.com", host._agencyA, Good)).Succeeded);
        Assert.Contains(host._warnings.Messages, m => m.Contains("not a range answer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_range_client_follows_no_redirect_waits_three_seconds_reads_a_megabyte_and_logs_no_address()
    {
        // The host's own registration, without the fake API: the handler chain AddRecordsIdentity builds.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRecordsIdentity();
        await using var provider = services.BuildServiceProvider();

        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(PwnedPasswordsRangeCheck.ClientName);
        var chain = new List<string>();
        while (handler is DelegatingHandler delegating)
        {
            chain.Add(delegating.GetType().Name);
            handler = delegating.InnerHandler!;
        }

        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
        // The address holds five hex characters of a new password's SHA-1: no logging handler writes it.
        Assert.DoesNotContain(chain, name => name.Contains("Logging", StringComparison.Ordinal));

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(PwnedPasswordsRangeCheck.ClientName);
        Assert.Equal(TimeSpan.FromSeconds(3), client.Timeout);
        Assert.Equal(1024 * 1024, client.MaxResponseContentBufferSize);
    }

    public static TheoryData<string> Outages => ["unreachable", "timeout", "503", "oversized"];

    [Theory]
    [MemberData(nameof(Outages))]
    public async Task Its_outage_leaves_the_bundled_check_and_a_warning(string outage)
    {
        using var host = new PasswordRulesTests(SignInSecurityOptions.PwnedPasswordsRangeCheckName);
        host._api.Answer = _ => outage switch
        {
            "unreachable" => throw new HttpRequestException("No such host is known."),
            "timeout" => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."),
            "503" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            // A well-formed answer that lists the password as breached, padded past the cap: only the cap makes it an outage.
            _ => Ok(OversizedBreachedAnswer()),
        };

        Assert.True((await host.CreateAsync("officer@example.com", host._agencyA, Good)).Succeeded);
        Assert.Single(host._api.Requests);
        Assert.Contains(host._warnings.Messages, m => m.Contains("only the bundled banned password list was checked"));
        Assert.DoesNotContain(host._warnings.Messages, m => m.Contains("harbor", StringComparison.OrdinalIgnoreCase));

        // The bundled list still refuses what it lists.
        Assert.Equal(Codes.Listed,
            Assert.Single((await host.CreateAsync("clerk@example.com", host._agencyA, "passwordpassword")).Errors).Code);
    }

    [Fact]
    public async Task An_unknown_setting_leaves_it_off_with_a_warning()
    {
        using var host = new PasswordRulesTests("Pwned");

        Assert.True((await host.CreateAsync("officer@example.com", host._agencyA, Good)).Succeeded);
        Assert.Empty(host._api.Requests);
        Assert.Contains(host._warnings.Messages, m => m.Contains("Authentication:PasswordRangeCheck"));
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<IdentityResult> CreateAsync(string email, Guid agencyId, string password)
    {
        IdentityResult result = IdentityResult.Success;
        await WithUsersAsync(async users => result = await users.CreateAsync(NewUser(email, agencyId), password));
        return result;
    }

    /// <summary>An account with <paramref name="primary"/> as its own agency and memberships of both, with a password that passes.</summary>
    private async Task<string> CreateWithAgenciesAsync(string email, Guid primary, Guid member)
    {
        Assert.True((await CreateAsync(email, primary, Good)).Succeeded);
        using var scope = _provider.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var id = (await auth.Users.SingleAsync(u => u.Email == email)).Id;
        auth.UserAgencies.Add(ApplicationUserAgency.Create(id, primary));
        auth.UserAgencies.Add(ApplicationUserAgency.Create(id, member));
        await auth.SaveChangesAsync();
        return id;
    }

    private async Task<IdentityResult> ResetAsync(string userId, string password)
    {
        IdentityResult result = IdentityResult.Success;
        await WithUsersAsync(async users =>
        {
            var user = (await users.FindByIdAsync(userId))!;
            result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), password);
        });
        return result;
    }

    private static ApplicationUser NewUser(string email, Guid agencyId) => new()
    {
        UserName = email,
        Email = email,
        EmailConfirmed = true,
        FirstName = "Jordan",
        LastName = "Blake",
        IsActive = true,
        JurisdictionId = Jurisdiction,
        AgencyId = agencyId,
    };

    private async Task WithUsersAsync(Func<UserManager<ApplicationUser>, Task> act)
    {
        using var scope = _provider.CreateScope();
        await act(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    private async Task SetMinimumAsync(Guid agency, string value)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.AgencyConfigurations.IgnoreQueryFilters()
            .SingleOrDefaultAsync(c => c.AgencyId == agency && c.Key == ConfigurationKeys.PasswordMinimumLength);
        if (existing is not null)
            existing.Update(value);
        else
            db.AgencyConfigurations.Add(new AgencyConfiguration(Jurisdiction, agency, ConfigurationKeys.PasswordMinimumLength, value));
        await db.SaveChangesAsync();
    }

    private static (string Prefix, string Suffix) Sha1(string password)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        return (hash[..5], hash[5..]);
    }

    private static string OversizedBreachedAnswer()
    {
        var (_, suffix) = Sha1(Good);
        var answer = new StringBuilder($"{suffix}:42\r\n");
        for (var n = 1; answer.Length <= PwnedPasswordsRangeCheck.MaxResponseBytes; n++)
            answer.Append(Padding(n)).Append("\r\n");
        return answer.ToString();
    }

    /// <summary>A padding line as the API sends it: a suffix no password has, with a count of 0.</summary>
    private static string Padding(int n) => $"{n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(35, 'F')}:0";

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    public void Dispose()
    {
        _provider.Dispose();
        _auth.Dispose();
        _app.Dispose();
    }

    private sealed record RangeRequest(Uri Uri, string? Padding);

    /// <summary>Stands in for the range API: records each request and answers with <see cref="Answer"/>.</summary>
    private sealed class FakeRangeApi : HttpMessageHandler
    {
        private readonly ConcurrentQueue<RangeRequest> _requests = new();

        public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        public IReadOnlyList<RangeRequest> Requests => [.. _requests];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue(new RangeRequest(request.RequestUri!,
                request.Headers.TryGetValues("Add-Padding", out var values) ? values.Single() : null));
            return Task.FromResult(Answer(request));
        }
    }

    private sealed class CapturedWarnings : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyList<string> Messages => [.. _messages];

        public ILogger CreateLogger(string categoryName) => new Logger(_messages);

        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning)
                    messages.Enqueue(formatter(state, exception));
            }
        }
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

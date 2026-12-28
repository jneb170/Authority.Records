using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Setup;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Account;

/// <summary>
/// Roadmap 1.5 PR 6b-1 (D14; CJIS IA-5 e; the owner's decision of 12 December, Q4): the bootstrapped Super's configured
/// password is temporary. A start with the settings creates the account marked for 7 days; a later start renews an expired
/// one for 7 more days only while the configured password is still the account's and unchanged by the Super, and never
/// touches a Super who has set their own.
/// </summary>
public sealed class SuperUserBootstrapperTests : IDisposable
{
    private const string Email = "super@example.test";
    private const string ConfiguredPassword = "Granite-Meadow-Lantern-5";
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly Clock _clock = new(Start);
    private readonly CapturedLog _log = new();
    private readonly IdentityTestHost _host;

    public SuperUserBootstrapperTests() =>
        _host = new IdentityTestHost(configure: s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)));

    [Fact]
    public async Task A_first_start_creates_the_Super_with_a_temporary_password_for_seven_days()
    {
        await RunAsync(ConfiguredPassword);

        var super = await SuperAsync();
        Assert.Equal(PasswordChangeReasons.Temporary, super.PasswordChangeRequired);
        Assert.Equal((Start + TemporaryPasswords.Lifetime).UtcDateTime, super.TemporaryPasswordExpiresUtc);
        Assert.DoesNotContain(_log.Messages, m => m.Contains("existed already", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_later_start_renews_an_expired_configured_password_only_while_it_is_still_the_Supers()
    {
        await RunAsync(ConfiguredPassword);

        _clock.Now = Start + TimeSpan.FromDays(3);
        await RunAsync(ConfiguredPassword);
        Assert.Equal((Start + TemporaryPasswords.Lifetime).UtcDateTime, (await SuperAsync()).TemporaryPasswordExpiresUtc);

        _clock.Now = Start + TimeSpan.FromDays(9);
        await RunAsync("Another-Configured-Phrase-4");
        Assert.Equal((Start + TemporaryPasswords.Lifetime).UtcDateTime, (await SuperAsync()).TemporaryPasswordExpiresUtc);

        await RunAsync(ConfiguredPassword);
        var renewed = await SuperAsync();
        Assert.Equal(PasswordChangeReasons.Temporary, renewed.PasswordChangeRequired);
        Assert.Equal((_clock.Now + TemporaryPasswords.Lifetime).UtcDateTime, renewed.TemporaryPasswordExpiresUtc);
    }

    [Fact]
    public async Task A_Super_who_set_their_own_password_is_never_touched()
    {
        await RunAsync(ConfiguredPassword);
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var super = (await users.FindByEmailAsync(Email))!;
            super.PasswordChangeRequired = null;
            super.TemporaryPasswordExpiresUtc = null;
            Assert.True((await users.UpdateAsync(super)).Succeeded);
        }
        _clock.Now = Start + TimeSpan.FromDays(30);

        await RunAsync(ConfiguredPassword);

        var after = await SuperAsync();
        Assert.Null(after.PasswordChangeRequired);
        Assert.Null(after.TemporaryPasswordExpiresUtc);
    }

    [Fact]
    public async Task An_account_that_existed_already_is_named_in_a_warning_to_give_its_agencies_another_administrator()
    {
        // 1.3R, R14: a Super user is no agency's administrator, and a start-up step has nobody to refuse.
        using (var scope = _host.Provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var administrator = new ApplicationUser { UserName = Email, Email = Email, FirstName = "Avery", LastName = "Admin", AgencyId = Guid.NewGuid() };
            Assert.True((await users.CreateAsync(administrator, IdentityTestHost.Password)).Succeeded);
        }

        await RunAsync(ConfiguredPassword);

        await SuperAsync();
        Assert.Single(_log.Messages, m => m.Contains("Make sure each agency they administered has another.", StringComparison.Ordinal));
    }

    private Task RunAsync(string password) => SuperUserBootstrapper.RunAsync(_host.Provider,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SuperUserBootstrapper.EmailConfigKey] = Email,
            [SuperUserBootstrapper.PasswordConfigKey] = password,
        }).Build(),
        _log);

    private async Task<ApplicationUser> SuperAsync()
    {
        using var scope = _host.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var super = Assert.Single(await users.GetUsersInRoleAsync(RoleNames.Super));
        Assert.Equal(Email, super.Email);
        return super;
    }

    public void Dispose() => _host.Dispose();

    private sealed class CapturedLog : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

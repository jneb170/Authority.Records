using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo seeder under the password rules (roadmap 1.5 PR 6a): on a fresh database it creates the shared demo account with
/// its published password (the demo exemption, D16) and the demo admin with <c>Demo:AdminPassword</c>, and when the rules
/// refuse that password it gives the admin a generated one with a warning instead of skipping the demo data. On a later start
/// a refused configured password leaves the admin's own as it is.
/// </summary>
public sealed class DemoSeederPasswordTests
{
    /// <summary>The local demo's default (<c>scripts/run-local-demo.sh</c>, <c>DEMO_ADMIN_PASSWORD</c>), which CI uses.</summary>
    private const string LocalDefaultPassword = "Orchard-Signal-Basalt-3";

    /// <summary>The local demo's default before PR 6a: it contains "admin", the demo admin's e-mail name and last name.</summary>
    private const string RefusedPassword = "Local-Admin-1!";

    [Fact]
    public async Task A_fresh_database_seeds_with_the_local_default_and_a_refused_value_later_changes_nothing()
    {
        await using var host = new Host(LocalDefaultPassword);
        await host.InitializeAsync();

        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, LocalDefaultPassword));
        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.Email, DemoUserDefaults.Password));
        Assert.True(await host.DemoIncidentsAsync() > 0);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("password rules", StringComparison.Ordinal));

        // A later start configured with a password the rules refuse: the admin keeps its own, with a warning.
        host.Services.GetRequiredService<IConfiguration>()[DemoUserDefaults.AdminPasswordConfigKey] = RefusedPassword;
        await DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoSeederPasswordTests)));

        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, LocalDefaultPassword));
        Assert.False(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, RefusedPassword));
        var warning = Assert.Single(host.Logs.Warnings, w => w.Contains("the demo admin password was not changed", StringComparison.Ordinal));
        Assert.Contains(RecordsPasswordValidator.Codes.ContainsUserName, warning);
        Assert.DoesNotContain(RefusedPassword, warning);
    }

    [Fact]
    public async Task A_reset_left_on_the_demo_admin_goes_at_the_next_start_with_the_configured_password_back()
    {
        // Roadmap 1.5 PR 6b-1 (D16): while the demo runs, the admin's password follows Demo:AdminPassword, so an
        // administrator's reset (a temporary password, a forced change) does not outlive the next start.
        await using var host = new Host(LocalDefaultPassword);
        await host.InitializeAsync();
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = (await users.FindByEmailAsync(DemoUserDefaults.AdminEmail))!;
            TemporaryPasswords.Mark(admin, DateTime.UtcNow);
            var token = await users.GeneratePasswordResetTokenAsync(admin);
            Assert.True((await users.ResetPasswordAsync(admin, token, "Copper-Lantern-Quarry-6")).Succeeded);
        }

        await DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoSeederPasswordTests)));

        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, LocalDefaultPassword));
        using var after = host.Services.CreateScope();
        var reread = (await after.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoUserDefaults.AdminEmail))!;
        Assert.Null(reread.PasswordChangeRequired);
        Assert.Null(reread.TemporaryPasswordExpiresUtc);
    }

    [Fact]
    public async Task A_refused_configured_password_on_a_fresh_database_gives_the_admin_a_generated_one_and_the_demo_data_is_seeded()
    {
        await using var host = new Host(RefusedPassword);
        await host.InitializeAsync();

        Assert.False(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, RefusedPassword));
        Assert.True(await host.HasPasswordAsync(DemoUserDefaults.AdminEmail));
        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.Email, DemoUserDefaults.Password));
        Assert.True(await host.DemoIncidentsAsync() > 0);

        var warning = Assert.Single(host.Logs.Warnings, w => w.Contains("Demo:AdminPassword does not meet the password rules", StringComparison.Ordinal));
        Assert.Contains("generated password", warning);
        Assert.DoesNotContain(RefusedPassword, warning);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("Demo seeding failed", StringComparison.Ordinal)
                                                      || w.Contains("Demo sample record seeding failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_another_configured_demo_account_the_seeded_one_gets_a_generated_password_and_the_demo_data_is_seeded()
    {
        await using var host = new Host(LocalDefaultPassword, loginEmail: "public@demo.example");
        await host.InitializeAsync();

        // Not the configured shared account, so not exempt (D16): its published password is refused, not used.
        Assert.False(await host.CheckPasswordAsync(DemoUserDefaults.Email, DemoUserDefaults.Password));
        Assert.True(await host.HasPasswordAsync(DemoUserDefaults.Email));
        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, LocalDefaultPassword));
        Assert.True(await host.DemoIncidentsAsync() > 0);

        var warning = Assert.Single(host.Logs.Warnings, w => w.Contains("is not the configured Demo:LoginEmail", StringComparison.Ordinal));
        Assert.Contains(RecordsPasswordValidator.Codes.TooShort, warning);
        Assert.DoesNotContain(DemoUserDefaults.Password, warning);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("Demo seeding failed", StringComparison.Ordinal)
                                                      || w.Contains("Demo sample record seeding failed", StringComparison.Ordinal));
    }

    /// <summary>The configuration example's value before PR 6a: it passes the length and context rules, but it is public.</summary>
    private const string PublishedExamplePassword = "Change-Me-1!";

    [Fact]
    public async Task On_a_later_start_a_refused_or_published_password_the_accounts_still_have_is_replaced()
    {
        await using var host = new Host(LocalDefaultPassword);
        await host.InitializeAsync();
        var configuration = host.Services.GetRequiredService<IConfiguration>();

        // The admin was given the example's password before the rules, and the host still configures it: it is not kept.
        await host.SetPasswordBeforeTheRulesAsync(DemoUserDefaults.AdminEmail, PublishedExamplePassword);
        configuration[DemoUserDefaults.AdminPasswordConfigKey] = PublishedExamplePassword;
        await host.SeedAgainAsync();
        Assert.False(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, PublishedExamplePassword));
        Assert.True(await host.HasPasswordAsync(DemoUserDefaults.AdminEmail));
        var replaced = Assert.Single(host.Logs.Warnings, w => w.Contains("was given a generated password", StringComparison.Ordinal));
        Assert.Contains(RecordsPasswordValidator.Codes.Listed, replaced);
        Assert.DoesNotContain(PublishedExamplePassword, replaced);

        // With no password configured, a published one the admin still has is replaced too (the legacy default always was).
        await host.SetPasswordBeforeTheRulesAsync(DemoUserDefaults.AdminEmail, RefusedPassword);
        configuration[DemoUserDefaults.AdminPasswordConfigKey] = string.Empty;
        await host.SeedAgainAsync();
        Assert.False(await host.CheckPasswordAsync(DemoUserDefaults.AdminEmail, RefusedPassword));
        Assert.True(await host.HasPasswordAsync(DemoUserDefaults.AdminEmail));

        // The seeded shared account, once Demo:LoginEmail names another: an ordinary account, so its published password is
        // replaced and it keeps lockout.
        Assert.True(await host.CheckPasswordAsync(DemoUserDefaults.Email, DemoUserDefaults.Password));
        configuration["Demo:LoginEmail"] = "public@demo.example";
        await host.SeedAgainAsync();
        Assert.False(await host.CheckPasswordAsync(DemoUserDefaults.Email, DemoUserDefaults.Password));
        Assert.True(await host.LockoutEnabledAsync(DemoUserDefaults.Email));
        Assert.Contains(host.Logs.Warnings, w => w.Contains("is not the configured Demo:LoginEmail, so it is an ordinary account", StringComparison.Ordinal));
        Assert.True(await host.DemoIncidentsAsync() > 0);
    }

    /// <summary>The real host with the demo on and <c>Demo:AdminPassword</c> set, capturing warnings.</summary>
    private sealed class Host(string adminPassword, string? loginEmail = null) : ApiTestHost
    {
        public DemoDatasetSeedTests.CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("Demo:AdminPassword", adminPassword);
            if (loginEmail is not null)
                builder.UseSetting("Demo:LoginEmail", loginEmail);
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }

        public async Task<bool> CheckPasswordAsync(string email, string password)
        {
            using var scope = Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email);
            Assert.NotNull(user);
            return await users.CheckPasswordAsync(user, password);
        }

        public Task SeedAgainAsync() =>
            DemoSeeder.SeedAsync(Services, Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoSeederPasswordTests)));

        /// <summary>Test arrangement only: a password set before the rules (roadmap 1.5 PR 6a), written as its hash.</summary>
        public async Task SetPasswordBeforeTheRulesAsync(string email, string password)
        {
            using var scope = Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(email))!;
            user.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ApplicationUser>>().HashPassword(user, password);
            Assert.True((await users.UpdateAsync(user)).Succeeded);
            Assert.True(await users.CheckPasswordAsync(user, password));
        }

        public async Task<bool> LockoutEnabledAsync(string email)
        {
            using var scope = Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            return await users.GetLockoutEnabledAsync((await users.FindByEmailAsync(email))!);
        }

        public async Task<bool> HasPasswordAsync(string email)
        {
            using var scope = Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            return await users.HasPasswordAsync((await users.FindByEmailAsync(email))!);
        }

        public async Task<int> DemoIncidentsAsync()
        {
            using var scope = Services.CreateScope();
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var agency = await auth.Agencies.AsNoTracking().SingleAsync(a => a.Code == DemoUserDefaults.AgencyCode);
            var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await app.Incidents.IgnoreQueryFilters().CountAsync(i => i.AgencyId == agency.Id);
        }
    }
}

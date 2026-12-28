using Infrastructure.IntegrationTests.Identity;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.5 PR 5a (D12) on PostgreSQL: the accounts migration set adds the step an authenticator code is recorded by, and of
/// requests giving one code at the same moment, each on a connection of its own, one is accepted.
/// </summary>
public sealed class PostgresSecondFactorTests
{
    private const string Email = "officer@example.test";

    [PostgresFact]
    public async Task Of_ten_requests_with_one_authenticator_code_at_once_one_is_accepted()
    {
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        var key = await MigrateAndEnrolAsync(services);

        // Three rounds, each with a code never used: the first of a round finds no step stored, or an older one.
        for (var round = 0; round < 3; round++)
        {
            var code = Totp.Code(key, PhoneClock.Time.AddSeconds(30 * (round - 1)));
            var accepted = await AtOnceAsync(services, 10, (users, user) =>
                users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, code));

            Assert.Single(accepted, a => a);
        }

        using var scope = services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleAsync();
        Assert.Equal(PhoneClock.Time.ToUnixTimeSeconds() / 30 + 1, stored.LastAuthenticatorStep);
    }

    [PostgresFact]
    public async Task Of_ten_requests_with_one_recovery_code_at_once_one_redeems_it()
    {
        using var database = new PostgresTestDatabase();
        await using var services = Services(database);
        await MigrateAndEnrolAsync(services);
        List<string> codes;
        using (var scope = services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            codes = [.. (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByEmailAsync(Email))!, 3))!];
        }

        var redeemed = await AtOnceAsync(services, 10, async (users, user) =>
            (await users.RedeemTwoFactorRecoveryCodeAsync(user, codes[0])).Succeeded);

        Assert.Single(redeemed, r => r);
        using var after = services.CreateScope();
        var manager = after.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Equal(2, await manager.CountRecoveryCodesAsync((await manager.FindByEmailAsync(Email))!));
    }

    /// <summary>
    /// <paramref name="check"/> by <paramref name="count"/> requests, each with a scope and a connection of its own and the
    /// account read before any of them starts.
    /// </summary>
    private static async Task<bool[]> AtOnceAsync(
        IServiceProvider services, int count, Func<UserManager<ApplicationUser>, ApplicationUser, Task<bool>> check)
    {
        var scopes = Enumerable.Range(0, count).Select(_ => services.CreateScope()).ToList();
        try
        {
            var requests = new List<(UserManager<ApplicationUser> Users, ApplicationUser User)>();
            foreach (var scope in scopes)
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                requests.Add((users, (await users.FindByEmailAsync(Email))!));
            }

            var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = requests.Select(async r =>
            {
                await go.Task;
                return await check(r.Users, r.User);
            }).ToList();
            go.SetResult();
            return await Task.WhenAll(running);
        }
        finally
        {
            scopes.ForEach(s => s.Dispose());
        }
    }

    private static ServiceProvider Services(PostgresTestDatabase database)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:PostgresAuthConnection"] = database.ConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(options =>
            global::Shared.Infrastructure.DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: true, configuration));
        services.AddKeyedSingleton<TimeProvider>(RecordsAuthenticatorTokenProvider.ClockKey, new PhoneClock());
        services.AddRecordsIdentity();
        services.AddSingleton<IAuditWriter>(new CapturingAuditWriter());
        return services.BuildServiceProvider();
    }

    /// <summary>Applies the accounts migration set, as the host does at start, and adds an officer with an authenticator; its key.</summary>
    private static async Task<string> MigrateAndEnrolAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = Email,
            Email = Email,
            EmailConfirmed = true,
            FirstName = "Test",
            LastName = "Officer",
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
        };
        Assert.True((await users.CreateAsync(user, "Amber-Harbor-Lantern-7")).Succeeded);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return (await users.GetAuthenticatorKeyAsync(user))!;
    }

    private sealed class PhoneClock : TimeProvider
    {
        public static readonly DateTimeOffset Time = new(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Time;
    }
}

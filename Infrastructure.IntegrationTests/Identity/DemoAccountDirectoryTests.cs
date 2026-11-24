using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Which users are demo accounts, read from the real Identity tables (#131): per-visitor accounts
/// and the shared demo account are; an Admin or any other real user is not.
/// </summary>
public sealed class DemoAccountDirectoryTests : IDisposable
{
    private const string DemoEmail = "demo@example.test";

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public DemoAccountDirectoryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DemoUserMatching.LoginEmailConfigKey] = DemoEmail })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddScoped<IDemoAccountDirectory, DemoAccountDirectory>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task Visitors_and_the_shared_demo_account_are_demo_accounts_admins_are_not()
    {
        var visitor = await CreateUserAsync($"visitor-1234-{Guid.NewGuid():N}@visitors.example.test", visitorClaim: true);
        var shared = await CreateUserAsync(DemoEmail);
        var admin = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.test");
        var unknown = Guid.NewGuid(); // e.g. a deleted visitor account or the system user

        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<IDemoAccountDirectory>();

        var demo = await directory.FindDemoAccountsAsync([visitor, shared, admin, unknown, Guid.Empty]);

        Assert.Equal(new HashSet<Guid> { visitor, shared }, demo);
    }

    [Fact]
    public async Task Empty_input_returns_nothing()
    {
        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<IDemoAccountDirectory>();

        Assert.Empty(await directory.FindDemoAccountsAsync([]));
    }

    private async Task<Guid> CreateUserAsync(string email, bool visitorClaim = false)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var user = new ApplicationUser { UserName = email, Email = email, FirstName = "Test", LastName = "User", IsActive = true };
        var created = await users.CreateAsync(user);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));

        if (visitorClaim)
            await users.AddClaimAsync(user, new Claim(DemoUserMatching.DemoVisitorClaimType, "2026-11-02T22:00:00.0000000Z"));

        return Guid.Parse(user.Id);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}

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

/// <summary>The agency's user list (unit personnel and members), read from the real Identity tables.</summary>
public sealed class UserDirectoryTests : IDisposable
{
    private static readonly Guid Agency = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public UserDirectoryTests() : this(null) { }

    private UserDirectoryTests(string? configuredDemoEmail)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            configuredDemoEmail is null ? [] : [new(DemoUserMatching.LoginEmailConfigKey, configuredDemoEmail)]).Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddScoped<IUserDirectory, UserDirectory>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task The_shared_demo_account_is_left_out_while_a_real_user_with_its_role_is_listed()
    {
        var real = await CreateUserAsync("Pat", "Lee", RoleNames.Supervisor, "pat.lee@example.com");
        var shared = await CreateUserAsync("Demo", "User", RoleNames.Supervisor, DemoUserMatching.DefaultDemoEmail);

        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();

        var ids = (await directory.GetAgencyUsersAsync(Agency)).Select(u => u.UserId).ToList();
        Assert.Contains(real, ids);
        Assert.DoesNotContain(shared, ids);
    }

    [Fact]
    public async Task A_configured_demo_email_is_the_one_left_out()
    {
        using var configured = new UserDirectoryTests("shared@demo.example.com");
        var shared = await configured.CreateUserAsync("Demo", "User", RoleNames.Supervisor, "shared@demo.example.com");
        var other = await configured.CreateUserAsync("Pat", "Lee", RoleNames.Supervisor, DemoUserMatching.DefaultDemoEmail);

        using var scope = configured._provider.CreateScope();
        var ids = (await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(Agency)).Select(u => u.UserId).ToList();
        Assert.DoesNotContain(shared, ids);
        Assert.Contains(other, ids);
    }

    private async Task<Guid> CreateUserAsync(string first, string last, string role, string email)
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new IdentityRole(role));

        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = first, LastName = last, IsActive = true, AgencyId = Agency,
        };
        var created = await users.CreateAsync(user);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return Guid.Parse(user.Id);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}

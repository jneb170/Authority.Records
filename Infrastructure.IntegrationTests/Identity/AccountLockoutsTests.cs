using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Which accounts cannot sign in now (<see cref="AccountLockouts"/>, roadmap 1.5) on the real Identity tables: what decides whether a
/// Super user may unlock an administrator.
/// </summary>
public sealed class AccountLockoutsTests : IDisposable
{
    private static readonly Guid Jurisdiction = Guid.Parse("60000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherJurisdiction = Guid.Parse("60000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset LongFromNow = DateTimeOffset.UtcNow.AddYears(100);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;

    public AccountLockoutsTests()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddScoped<IAccountLockouts, AccountLockouts>();
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task The_locked_are_the_active_accounts_of_the_jurisdiction_whose_lockout_has_not_ended_by_name()
    {
        var walsh = await CreateAsync("Pat", "Walsh", u =>
        {
            u.LockoutEnd = LongFromNow;
            TemporaryPasswords.Mark(u, DateTime.UtcNow - TemporaryPasswords.Lifetime);
        });
        var adams = await CreateAsync("Lee", "Adams", u => u.LockoutEnd = LongFromNow);
        var free = await CreateAsync("Sam", "Free");
        var over = await CreateAsync("Kim", "Over", u => u.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(-1));
        var exempt = await CreateAsync("Dee", "Mo", u => (u.LockoutEnd, u.LockoutEnabled) = (LongFromNow, false));
        var left = await CreateAsync("Ray", "Left", u => (u.LockoutEnd, u.IsActive) = (LongFromNow, false));
        var elsewhere = await CreateAsync("Joy", "Far", u => (u.LockoutEnd, u.JurisdictionId) = (LongFromNow, OtherJurisdiction));

        var locked = await Lockouts().GetLockedOutAsync(Jurisdiction);

        Assert.Equal(
            [new LockedOutAccount(adams, "Lee Adams", "lee.adams@example.com", false), new LockedOutAccount(walsh, "Pat Walsh", "pat.walsh@example.com", true)],
            locked);
        foreach (var (id, isLocked) in new[] { (walsh, true), (elsewhere, true), (free, false), (over, false), (exempt, false), (left, false), (Guid.NewGuid(), false) })
            Assert.Equal(isLocked, await Lockouts().IsLockedOutAsync(id));
    }

    [Fact]
    public async Task Somebody_locked_deactivated_without_a_password_or_with_one_that_ran_out_is_not_able_to_sign_in()
    {
        var free = await CreateAsync("Sam", "Free");
        var over = await CreateAsync("Kim", "Over", u => u.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(-1));
        var newcomer = await CreateAsync("New", "Comer", u => TemporaryPasswords.Mark(u, DateTime.UtcNow));
        // A new password is due, but the old one still signs in.
        var recovering = await CreateAsync("Re", "Covering", u => u.PasswordChangeRequired = PasswordChangeReasons.Recovery);
        var locked = await CreateAsync("Pat", "Walsh", u => u.LockoutEnd = LongFromNow);
        var left = await CreateAsync("Ray", "Left", u => u.IsActive = false);
        var late = await CreateAsync("Too", "Late", u => TemporaryPasswords.Mark(u, DateTime.UtcNow - TemporaryPasswords.Lifetime));
        var none = await CreateAsync("No", "Password", u => u.PasswordHash = null);

        var able = await Lockouts().GetAbleToSignInAsync([free, over, newcomer, recovering, locked, left, late, none, Guid.NewGuid()]);

        Assert.Equal(new[] { free, over, newcomer, recovering }.Order(), able.Order());
        Assert.Empty(await Lockouts().GetAbleToSignInAsync([]));
    }

    private IAccountLockouts Lockouts() => _provider.GetRequiredService<IAccountLockouts>();

    private async Task<Guid> CreateAsync(string first, string last, Action<ApplicationUser>? change = null)
    {
        using var scope = _provider.CreateScope();
        var email = $"{first}.{last}@example.com".ToLowerInvariant();
        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = first, LastName = last, JurisdictionId = Jurisdiction, AgencyId = Guid.NewGuid(),
        };
        var created = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().CreateAsync(user, "Harbor-Willow-Signal-4");
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        change?.Invoke(user);
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().SaveChangesAsync();
        return Guid.Parse(user.Id);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// The custody key ring (roadmap 1.11, D21) for a records context built by hand: such a context refuses to save a custody event
/// without one. Its keys live in an accounts database of their own (SQLite in memory), protected by Data Protection keys that
/// <see cref="LoseDataProtectionKeys"/> replaces, as a host whose key volume was lost would have them.
/// </summary>
public sealed class TestCustodyKeys : IDisposable
{
    private readonly SqliteConnection _accounts = new("DataSource=:memory:");
    private ServiceProvider _services;

    public TestCustodyKeys()
    {
        _accounts.Open();
        _services = Build(new EphemeralDataProtectionProvider());
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    /// <summary>The ring contexts are given.</summary>
    public AuditCustodyKeyRing Ring => _services.GetRequiredService<AuditCustodyKeyRing>();

    /// <summary>
    /// A new process over the same accounts database whose Data Protection keys are new, so no key stored before can be read:
    /// <see cref="Ring"/> is then that process's ring.
    /// </summary>
    public void LoseDataProtectionKeys()
    {
        var previous = _services;
        _services = Build(new EphemeralDataProtectionProvider());
        previous.Dispose();
    }

    private ServiceProvider Build(IDataProtectionProvider protection)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(protection);
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_accounts));
        services.AddSingleton<AuditCustodyKeyRing>();
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _accounts.Dispose();
    }
}

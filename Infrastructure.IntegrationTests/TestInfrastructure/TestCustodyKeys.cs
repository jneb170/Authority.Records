using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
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

    /// <summary>The ring whose key MACs each audit row, in the same accounts database.</summary>
    public AuditKeyRing AuditRing => _services.GetRequiredService<AuditKeyRing>();

    /// <summary>
    /// Gives the services of a records test both rings, the interceptor that MACs each audit row as it is saved, and the check of an evidence
    /// chain against those rows, as <c>AddInfrastructure</c> registers them. Over the rings of now: what is saved after
    /// <see cref="LoseDataProtectionKeys"/> is saved with the keys of the process that began then.
    /// </summary>
    public void AddTo(IServiceCollection services)
    {
        services.AddTransient(_ => Ring);
        services.AddTransient(_ => AuditRing);
        services.AddSingleton<AuditSealSignal>();
        services.AddTransient<AuditRowMacInterceptor>();
        services.AddTransient(_ => Verification());
    }

    /// <summary>The check of an evidence chain with these keys and what this accounts database says of the trail.</summary>
    public IEvidenceChainVerification Verification() => new EvidenceChainVerifier(AuditRing, Ring, _services.GetRequiredService<IServiceScopeFactory>());

    /// <summary>
    /// What the host does with the audit trail of the records <paramref name="records"/> opens: its start-up step (an epoch), the sealing of every
    /// row waiting and, when <paramref name="verify"/>, the scheduled check of the whole trail.
    /// </summary>
    public async Task SealAsync(Func<AppDbContext> records, bool verify = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(AuditRing);
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_accounts));
        services.AddScoped(_ => records());
        services.AddSingleton<AuditAlertBook>();
        services.AddSingleton<AuditBreakReporter>();
        services.AddSingleton<AuditEpochService>();
        services.AddSingleton<AuditChainSealer>();
        services.AddSingleton<AuditChainVerifier>();
        await using var host = services.BuildServiceProvider();
        await host.GetRequiredService<AuditEpochService>().EnsureAsync(recordsDatabaseEmpty: false, CancellationToken.None);
        while (await host.GetRequiredService<AuditChainSealer>().SealBatchAsync(CancellationToken.None) > 0)
        {
        }
        if (verify)
            await host.GetRequiredService<AuditChainVerifier>().VerifyAsync(forceFull: true, CancellationToken.None);
    }

    /// <summary>Changes what the accounts database says of the trail, as the application would with its key or as somebody at its console could.</summary>
    public async Task InAccountsAsync(Func<AuthDbContext, Task> change)
    {
        await using var scope = _services.CreateAsyncScope();
        await change(scope.ServiceProvider.GetRequiredService<AuthDbContext>());
    }

    /// <summary>
    /// A new process over the same accounts database whose Data Protection keys are new, so no key stored before can be read:
    /// <see cref="Ring"/> and <see cref="AuditRing"/> are then that process's.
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
        services.AddSingleton<AuditKeyRing>();
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _accounts.Dispose();
    }
}

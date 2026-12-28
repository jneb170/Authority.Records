using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Security;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// The field key ring and protector (roadmap 1.6 D13; 1G.0 PR 2, D30) for a test: the ring's keys live in an accounts
/// database of their own (SQLite in memory), wrapped by Data Protection keys that <see cref="LoseDataProtectionKeys"/> replaces,
/// as a host whose key volume was lost would have them. <see cref="Restart"/> is a new process over the same keys.
/// </summary>
public sealed class TestFieldKeys : IDisposable
{
    private readonly SqliteConnection _accounts = new("DataSource=:memory:");
    private readonly TimeProvider _time;
    private readonly IDataProtectionProvider _original = new EphemeralDataProtectionProvider();
    private readonly SwitchableProtection _protection;
    private ServiceProvider _services;

    public TestFieldKeys(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _protection = new SwitchableProtection(_original);
        _accounts.Open();
        _services = Build();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    /// <summary>This process's ring.</summary>
    public FieldKeyRing Ring => _services.GetRequiredService<FieldKeyRing>();

    /// <summary>This process's protector, over <see cref="Ring"/>.</summary>
    public IFieldProtector Protector => _services.GetRequiredService<IFieldProtector>();

    /// <summary>The accounts database's rows of the ring, as stored.</summary>
    public List<FieldKey> StoredKeys()
    {
        using var scope = _services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AuthDbContext>().FieldKeys.AsNoTracking().OrderBy(k => k.CreatedUtc).ToList();
    }

    /// <summary>A new process over the same accounts database and the same Data Protection keys.</summary>
    public void Restart() => Replace(Build());

    /// <summary>A new process whose Data Protection keys are new, so no key stored before can be read.</summary>
    public void LoseDataProtectionKeys()
    {
        _protection.Inner = new EphemeralDataProtectionProvider();
        Replace(Build());
    }

    /// <summary>The Data Protection keys lost before are back (the volume restored), while this process keeps running.</summary>
    public void RestoreDataProtectionKeys() => _protection.Inner = _original;

    /// <summary>A second process at once, over the same accounts database and Data Protection keys, with its own ring.</summary>
    public (FieldKeyRing Ring, IFieldProtector Protector, IDisposable Process) SecondProcess()
    {
        var services = Build();
        return (services.GetRequiredService<FieldKeyRing>(), services.GetRequiredService<IFieldProtector>(), services);
    }

    private void Replace(ServiceProvider next)
    {
        var previous = _services;
        _services = next;
        previous.Dispose();
    }

    private ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDataProtectionProvider>(_protection);
        services.AddSingleton(_time);
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_accounts));
        services.AddSingleton<FieldKeyRing>();
        services.AddSingleton<IFieldProtector, FieldProtector>();
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _accounts.Dispose();
    }

    /// <summary>The host's Data Protection keys as they are now: a test can lose them and bring them back.</summary>
    private sealed class SwitchableProtection(IDataProtectionProvider inner) : IDataProtectionProvider
    {
        public IDataProtectionProvider Inner { get; set; } = inner;

        public IDataProtector CreateProtector(string purpose) => Inner.CreateProtector(purpose);
    }
}

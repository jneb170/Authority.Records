using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Security;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The field key ring (roadmap 1.6 D13; 1G.0 PR 2, D30) on a migrated PostgreSQL accounts database, as production runs it:
/// two processes making the first keys at once end with one current key of each purpose, which both use, because the
/// unique index on the current key refuses the second and the loser reads the winner's.
/// </summary>
public sealed class PostgresFieldKeyRingTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresFieldKeyRingTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var accounts = _database.CreateAuthContext();
            accounts.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task Two_processes_making_the_first_keys_at_once_end_with_one_key_of_each_purpose()
    {
        var protection = new EphemeralDataProtectionProvider(); // One host's Data Protection keys, shared by both processes.
        await using var first = Process(protection);
        await using var second = Process(protection);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var loading = new[] { first, second }.Select(async process =>
        {
            await start.Task;
            await process.GetRequiredService<FieldKeyRing>().EnsureLoadedAsync();
        }).ToList();
        start.SetResult();
        await Task.WhenAll(loading).WaitAsync(TimeSpan.FromMinutes(1));

        await using (var accounts = _database!.CreateAuthContext())
        {
            var keys = await accounts.FieldKeys.AsNoTracking().ToListAsync();
            Assert.Equal(2, keys.Count);
            Assert.Equal(FieldKeyPurposes.All.Order(StringComparer.Ordinal), keys.Select(k => k.Purpose).Order(StringComparer.Ordinal));
            Assert.All(keys, k => Assert.Null(k.RetiredUtc));
        }

        // Both use the same keys: what one protects the other opens, and they digest alike.
        var value = Encoding.UTF8.GetBytes("Quillfeather, Marisol");
        const string context = "InterfaceMessageContents:00000000-0000-0000-0000-000000000001";
        var made = await first.GetRequiredService<IFieldProtector>().ProtectAsync(value, context);
        Assert.Equal(value, await second.GetRequiredService<IFieldProtector>().RevealAsync(made, context));
        Assert.Equal(await first.GetRequiredService<IFieldProtector>().DigestAsync(value, context),
            await second.GetRequiredService<IFieldProtector>().DigestAsync(value, context));
    }

    [PostgresFact]
    public async Task A_rotation_keeps_the_retired_key_and_the_unique_index_allows_one_current_key()
    {
        await using var process = Process(new EphemeralDataProtectionProvider());
        var ring = process.GetRequiredService<FieldKeyRing>();
        var protector = process.GetRequiredService<IFieldProtector>();
        var value = Encoding.UTF8.GetBytes("Quillfeather, Marisol");
        var old = await protector.ProtectAsync(value, "Rotation");

        await ring.RotateAsync();
        await ring.RotateAsync();

        Assert.Equal(value, await protector.RevealAsync(old, "Rotation"));
        Assert.True(await protector.NeedsNewKeyAsync(old));
        await using var accounts = _database!.CreateAuthContext();
        var fieldKeys = await accounts.FieldKeys.AsNoTracking().Where(k => k.Purpose == FieldKeyPurposes.Field).ToListAsync();
        Assert.Equal(3, fieldKeys.Count);
        Assert.Single(fieldKeys, k => k.RetiredUtc is null);
    }

    private ServiceProvider Process(IDataProtectionProvider protection)
    {
        var database = _database!;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(protection);
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<AuthDbContext>(o => o.UseNpgsql(database.ConnectionString));
        services.AddSingleton<FieldKeyRing>();
        services.AddSingleton<IFieldProtector, FieldProtector>();
        return services.BuildServiceProvider();
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The notice for every agency (roadmap 1.6, D32) on a migrated PostgreSQL accounts database: one row at most, whoever is first, and
/// read by the <c>check-notice</c> command's reader without writing.
/// </summary>
public sealed class PostgresInstallationNoticeTests : IDisposable
{
    private static readonly DateTime At = new(2027, 1, 10, 4, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SetAt = new(2027, 1, 8, 15, 30, 12, DateTimeKind.Utc);
    private readonly PostgresTestDatabase? _database;

    public PostgresInstallationNoticeTests()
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

    private ServiceProvider Process() => new ServiceCollection()
        .AddDbContext<AuthDbContext>(o => o.UseNpgsql(_database!.ConnectionString))
        .BuildServiceProvider();

    private static InstallationNoticeStore Store(IServiceProvider process) => new(process.GetRequiredService<IServiceScopeFactory>());

    [PostgresFact]
    public async Task Two_first_notices_at_once_end_with_one_and_the_other_is_told_of_it()
    {
        await using var process = Process();
        // The other first notice, saved but not committed yet: the store finds none and waits for it at the row's key.
        await using var other = _database!.CreateAuthContext();
        await using var held = await other.Database.BeginTransactionAsync();
        other.InstallationNotices.Add(InstallationNotice.Create("Theirs", At, Guid.NewGuid(), SetAt));
        await other.SaveChangesAsync();

        var mine = Store(process).SetAsync("Mine", At.AddDays(1), Guid.NewGuid(), SetAt, expectedVersion: null);
        await UntilASessionWaitsForALockAsync();
        await held.CommitAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => mine.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal("Theirs", (await Store(process).FindAsync())!.Message);
    }

    [PostgresFact]
    public async Task Two_changes_of_one_notice_at_once_end_with_one()
    {
        await using var process = Process();
        var there = await Store(process).SetAsync("First", At, Guid.NewGuid(), SetAt, expectedVersion: null);
        await using var other = _database!.CreateAuthContext();
        await using var held = await other.Database.BeginTransactionAsync();
        (await other.InstallationNotices.SingleAsync()).Set("Theirs", At, Guid.NewGuid(), SetAt.AddHours(1));
        await other.SaveChangesAsync();

        var mine = Store(process).SetAsync("Mine", At, Guid.NewGuid(), SetAt.AddHours(1), there.Version);
        await UntilASessionWaitsForALockAsync();
        await held.CommitAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => mine.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal("Theirs", (await Store(process).FindAsync())!.Message);
    }

    [PostgresFact]
    public void The_database_itself_holds_one_notice_at_most()
    {
        const string columns = "INSERT INTO auth.\"InstallationNotices\" (\"Id\", \"Message\", \"AtUtc\", \"SetAtUtc\", \"SetByUserId\", \"ConcurrencyStamp\") VALUES ";
        const string rest = ", 'x', now(), now(), gen_random_uuid(), gen_random_uuid())";
        _database!.Query($"{columns}(1{rest}");
        Assert.Equal("23514", Assert.Throws<PostgresException>(() => _database.Query($"{columns}(2{rest}")).SqlState); // the check
        Assert.Equal("23505", Assert.Throws<PostgresException>(() => _database.Query($"{columns}(1{rest}")).SqlState); // the key
    }

    [PostgresFact]
    public async Task The_release_check_reads_it_in_a_session_that_cannot_write()
    {
        var readOnly = new NpgsqlConnectionStringBuilder(_database!.ConnectionString) { Options = "-c default_transaction_read_only=on" }.ConnectionString;
        // The accounts database is all it is given: production's provider, and no records database.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DatabaseProviderResolver.PostgresAuthConnectionStringName}"] = readOnly,
        }).Build();
        Assert.Null(await InstallationNoticeReader.ReadAsync(configuration));

        await using var process = Process();
        var set = await Store(process).SetAsync("Restart for an update.", At, Guid.NewGuid(), SetAt, expectedVersion: null);

        var read = (await InstallationNoticeReader.ReadAsync(configuration))!;
        Assert.Equal(set, read);
        Assert.Equal((At, DateTimeKind.Utc, SetAt, DateTimeKind.Utc), (read.AtUtc, read.AtUtc.Kind, read.SetAtUtc, read.SetAtUtc.Kind));
    }

    /// <summary>Waits until another session of this database waits for a lock, so the two saves have met.</summary>
    private async Task UntilASessionWaitsForALockAsync()
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        while (_database!.Query("SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").Count == 0)
            await Task.Delay(20, guard.Token);
    }
}

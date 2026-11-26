using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4 on the production SQLite provider, whose async commands ignore their token once started: an access row
/// that cannot be written because another connection holds the write lock fails within the behavior's write timeout,
/// not the provider's default 30 s, after one retry; and a lock released in time lets the retry write it.
/// </summary>
public sealed class AuditWriterBusyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("audit-busy-").FullName;

    private string ConnectionString => $"Data Source={Path.Combine(_directory, "app.db")};Cache=Shared;Foreign Keys=True";

    [Theory]
    [InlineData(0)]
    // A row with several subjects is saved in a transaction, whose BEGIN waits on the connection's own timeout.
    [InlineData(3)]
    public async Task A_locked_database_fails_the_write_after_two_bounded_attempts(int subjects)
    {
        await using var provider = await BuildAsync();
        await using var holder = await HoldWriteLockAsync();

        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(() => WriteAsync(provider, subjects));
        watch.Stop();

        // Two attempts of AttemptTimeout and the delay between them, inside the behavior's 5 s, not the default 30 s.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"took {watch.Elapsed}");
        Assert.True(watch.Elapsed > AppDbContextAuditWriter.AttemptTimeout * 1.5, $"no retry: took {watch.Elapsed}");
    }

    [Fact]
    public async Task A_lock_released_before_the_retry_gives_up_lets_the_row_be_written()
    {
        await using var provider = await BuildAsync();
        var holder = await HoldWriteLockAsync();

        // Released after the first attempt has given up, while the retry is still waiting. A thread of its own, so a
        // busy thread pool (the suite runs test classes in parallel) cannot hold the release back past the retry.
        var release = new Thread(() =>
        {
            Thread.Sleep(AppDbContextAuditWriter.AttemptTimeout + TimeSpan.FromMilliseconds(400));
            holder.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }) { IsBackground = true };
        release.Start();

        await WriteAsync(provider);
        release.Join();

        using var scope = provider.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogReadModels.CountAsync());
    }

    private async Task<ServiceProvider> BuildAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(ConnectionString), ServiceLifetime.Transient);
        services.AddScoped<ITenantProvider>(_ => new NoTenant());
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(Guid.Empty));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();
        services.AddScoped<IApplicationDbContextFactory, OwnedAppDbContextFactory>();
        services.AddScoped<IAuditWriter, AppDbContextAuditWriter>();
        var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE HeldLock (Id INTEGER);");
        return provider;
    }

    /// <summary>Another connection's open write transaction, as a long rebuild or import holds it.</summary>
    private async Task<SqliteTransactionHolder> HoldWriteLockAsync()
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        var transaction = connection.BeginTransaction(deferred: false);
        await using (var write = connection.CreateCommand())
        {
            write.Transaction = transaction;
            write.CommandText = "INSERT INTO HeldLock (Id) VALUES (1);";
            await write.ExecuteNonQueryAsync();
        }
        return new SqliteTransactionHolder(connection, transaction);
    }

    private static async Task WriteAsync(IServiceProvider provider, int subjects = 0)
    {
        using var scope = provider.CreateScope();
        // The behavior's own token: what AuditBehavior passes.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.View),
            ActionType = nameof(AuditKind.View),
            EventType = "ViewThing",
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            Source = AuditSources.Web,
            Message = "Viewed a thing.",
            Subjects = Enumerable.Range(1, subjects).Select(n => AuditSubject.ByNumber(AuditSubjects.Name, n)).ToList(),
        }, timeout.Token);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A pooled handle can outlive the test briefly; the temp directory is cleaned up by the OS.
        }
    }

    private sealed class SqliteTransactionHolder(SqliteConnection connection, SqliteTransaction transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class NoTenant : ITenantProvider
    {
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}

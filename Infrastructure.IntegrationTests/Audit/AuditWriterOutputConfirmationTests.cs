using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4 with 1.7, on the production writer and SQLite provider: the outputs an access row confirms become
/// Completed in the row's own transaction, and stay Prepared when the row cannot be written. Records release (1.19)
/// relies on it: a copy is issued only while its output is Completed.
/// </summary>
[Collection(AuditWriterTiming.Name)]
public sealed class AuditWriterOutputConfirmationTests : IDisposable
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private readonly string _directory = Directory.CreateTempSubdirectory("audit-outputs-").FullName;

    private string ConnectionString => $"Data Source={Path.Combine(_directory, "app.db")};Cache=Shared;Foreign Keys=True";

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task A_row_that_confirms_an_output_completes_it_with_the_row(int subjects)
    {
        await using var provider = await BuildAsync();
        var prepared = await PrepareAsync(provider);
        var other = await PrepareAsync(provider);

        await WriteAsync(provider, Entry(subjects, [prepared]));

        Assert.Equal(RecordOutputs.Completed, await OutcomeAsync(provider, prepared));
        // Only the outputs the row names.
        Assert.Equal(RecordOutputs.Prepared, await OutcomeAsync(provider, other));
        using var scope = provider.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogReadModels
            .IgnoreQueryFilters().CountAsync(a => a.Category == AuditCategories.Of(AuditKind.Print)));
    }

    [Fact]
    public async Task A_row_that_cannot_be_written_leaves_its_output_prepared()
    {
        await using var provider = await BuildAsync();
        var prepared = await PrepareAsync(provider);
        await using (var holder = await HoldWriteLockAsync())
            await Assert.ThrowsAnyAsync<Exception>(() => WriteAsync(provider, Entry(0, [prepared])));

        Assert.Equal(RecordOutputs.Prepared, await OutcomeAsync(provider, prepared));
        using var scope = provider.CreateScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogReadModels
            .IgnoreQueryFilters().CountAsync(a => a.Category == AuditCategories.Of(AuditKind.Print)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task An_access_row_whose_own_insert_fails_leaves_its_output_prepared(int subjects)
    {
        // The row's insert itself fails (its id is taken), after the writer has begun: an update run outside the row's
        // transaction, before it or on its own, would leave the output Completed with no access row.
        await using var provider = await BuildAsync();
        var prepared = await PrepareAsync(provider);
        var entry = Entry(subjects, [prepared]);
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AuditLogReadModels.Add(Modules.Records.Application.ReadModels.AuditLogReadModel.CreateAccess(entry with { Subjects = [], ConfirmsOutputs = [] }, null));
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => WriteAsync(provider, entry));

        Assert.Equal(RecordOutputs.Prepared, await OutcomeAsync(provider, prepared));
    }

    [Fact]
    public async Task A_refused_output_is_never_completed()
    {
        await using var provider = await BuildAsync();
        Guid refused;
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var output = RecordOutput.RefusedExport(Jurisdiction, Agency, 2026, 2, RecordOutputs.NameList, RecordOutputs.Csv,
                "all names", 90_000, User, DateTime.UtcNow);
            db.RecordOutputs.Add(output);
            await db.SaveChangesAsync();
            refused = output.Id;
        }

        await WriteAsync(provider, Entry(0, [refused]));

        Assert.Equal(RecordOutputs.Refused, await OutcomeAsync(provider, refused));
    }

    private async Task<ServiceProvider> BuildAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(ConnectionString), ServiceLifetime.Transient);
        services.AddScoped<ITenantProvider>(_ => new FixedTenant());
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(User));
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

    private static long _number;

    private static async Task<Guid> PrepareAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var output = RecordOutput.Print(Jurisdiction, Agency, 2026, Interlocked.Increment(ref _number), RecordOutputs.NamePrint,
            RecordOutputs.BrowserPrint, "Name", Guid.NewGuid(), 1001, [], null, User, DateTime.UtcNow, prepared: true);
        db.RecordOutputs.Add(output);
        await db.SaveChangesAsync();
        return output.Id;
    }

    private static async Task<string> OutcomeAsync(IServiceProvider provider, Guid outputId)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().RecordOutputs.IgnoreQueryFilters()
            .Where(o => o.Id == outputId).Select(o => o.Outcome).SingleAsync();
    }

    private static async Task WriteAsync(IServiceProvider provider, AuditAccessEntry entry)
    {
        using var scope = provider.CreateScope();
        using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
        await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(entry, timeout.Token);
    }

    private static AuditAccessEntry Entry(int subjects, IReadOnlyList<Guid> outputs) => new()
    {
        Category = AuditCategories.Of(AuditKind.Print),
        ActionType = nameof(AuditKind.Print),
        EventType = "RecordNamePrintCommand",
        Outcome = AuditOutcomes.Succeeded,
        Severity = "Information",
        OccurredOnUtc = DateTime.UtcNow,
        JurisdictionId = Jurisdiction,
        AgencyId = Agency,
        UserId = User,
        Source = AuditSources.Web,
        Message = "Printed name 1001.",
        Subjects = Enumerable.Range(1, subjects).Select(n => AuditSubject.ByNumber(AuditSubjects.Name, n)).ToList(),
        ConfirmsOutputs = outputs,
    };

    /// <summary>Another connection's open write transaction, as a long rebuild or import holds it.</summary>
    private async Task<IAsyncDisposable> HoldWriteLockAsync()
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
        return new Held(connection, transaction);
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

    private sealed class Held(SqliteConnection connection, SqliteTransaction transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class FixedTenant : ITenantProvider
    {
        public Guid GetAgencyId() => Agency;
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetUserId() => User;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}

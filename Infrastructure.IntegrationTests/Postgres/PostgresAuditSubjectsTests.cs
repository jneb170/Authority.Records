using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.4 on PostgreSQL: an access row's listed subjects are inserted set-based through the provider's own type
/// mappings and quoting, so they read back through EF exactly as written, ids, numbers and nulls alike.
/// </summary>
public sealed class PostgresAuditSubjectsTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresAuditSubjectsTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    [PostgresFact]
    public async Task A_rows_listed_subjects_read_back_as_written()
    {
        var database = _database!;
        var subjects = Enumerable.Range(1, 1_000)
            .Select(n => n % 3 == 0
                ? AuditSubject.ByNumber(AuditSubjects.Incident, n)
                : new AuditSubject(AuditSubjects.Name, Guid.NewGuid(), n % 2 == 0 ? n : null))
            .ToList();
        var entry = new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.Search),
            ActionType = nameof(AuditKind.Search),
            EventType = "SearchNamesQuery",
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            Source = AuditSources.Web,
            Message = "Searched (SearchNames): 1000 results.",
            Subjects = subjects,
            ResultCount = subjects.Count,
        };

        await using var services = new ServiceCollection()
            .AddScoped<IApplicationDbContextFactory>(_ => new Contexts(database))
            .BuildServiceProvider();
        var writer = new AppDbContextAuditWriter(new AuditDisplayNameCache(), services.GetRequiredService<IServiceScopeFactory>());
        await writer.WriteAsync(entry, CancellationToken.None);

        await using var read = database.CreateAppContext();
        var row = await read.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking()
            .SingleAsync(a => a.Id == entry.Id);
        Assert.Equal(
            subjects.Select(s => (s.RecordType, s.RecordId, s.RecordNumber)),
            row.Subjects.OrderBy(s => s.Ordinal).Select(s => (s.RecordType, s.RecordId, s.RecordNumber)));
    }

    public void Dispose() => _database?.Dispose();

    private sealed class Contexts(PostgresTestDatabase database) : IApplicationDbContextFactory
    {
        public ApplicationDbContextLease Create() => new(database.CreateAppContext(), ownsContext: true);
    }
}

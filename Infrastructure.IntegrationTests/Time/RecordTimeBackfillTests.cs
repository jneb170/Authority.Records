using Modules.Records.Domain.Common;
using Infrastructure.IntegrationTests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Time;

/// <summary>
/// #134 step 3: the startup backfill fills the UTC, offset and zone columns of records saved before they existed,
/// the same way the writers now fill them, and a second run changes nothing.
/// </summary>
public sealed class RecordTimeBackfillTests : RecordTimeHarness
{
    private static DateTime Local(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public async Task FreshDatabase_HasNothingToBackfill()
    {
        var result = await BackfillAsync();

        Assert.Equal(0, result.Changed);
        Assert.Equal(0, result.Failed);
        Assert.DoesNotContain(Log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task RecordsCreatedSinceStep2_NeedNoBackfill()
    {
        await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));

        Assert.Equal(0, (await BackfillAsync()).Changed);
    }

    [Fact]
    public async Task Backfill_FillsOldRows_ExactlyAsTheWritersDo_InBatches()
    {
        var nameId = await CreateNameAsync();
        var arrests = new[]
        {
            await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId),
            await CreateArrestAsync(Local(2025, 1, 10, 0, 0), nameId, timeUnknown: true),     // date only: time unknown
            await CreateArrestAsync(Local(2025, 11, 2, 1, 30), nameId, AmbiguousTimeChoice.Standard), // the repeated fall-back hour, read as the backfill reads it
        };
        var citations = new[]
        {
            await CreateCitationAsync(Local(2025, 3, 9, 3, 30)),          // after the spring-forward gap; see below
            await CreateCitationAsync(Local(2025, 12, 24, 16, 45)),
        };
        var incidents = new[]
        {
            await CreateIncidentAsync(Utc(2025, 11, 2, 6, 30)),           // 01:30 CDT
            await CreateIncidentAsync(Utc(2025, 11, 2, 7, 30)),           // 01:30 CST
            await CreateIncidentAsync(null),
        };

        await ForgetRecordTimesAsync();

        // A row written before step 4 could hold a wall-clock time in the spring-forward gap (02:30), which the
        // writers now refuse or store as the time after the gap. The backfill reads it forward past the gap, to the
        // same instant the writer stored for 03:30.
        var gapCitationId = citations[0].Id;
        await Query(db => db.Citations.Where(c => c.Id == gapCitationId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.IssueDate, Local(2025, 3, 9, 2, 30))));

        var result = await BackfillAsync(batchSize: 2);

        Assert.Equal((3, 2, 3), (result.Arrests.Filled, result.Citations.Filled, result.Incidents.Filled));
        Assert.Equal((3, 2, 3), (result.ArrestReadModels.Filled, result.CitationReadModels.Filled, result.IncidentReadModels.Filled));
        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Arrests.Ambiguous);
        Assert.Equal(1, result.Citations.Nonexistent);
        Assert.Contains(Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("happens twice"));
        Assert.Contains(Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("does not exist"));

        foreach (var before in arrests)
        {
            var after = await ArrestAsync(before.Id);
            Assert.Equal(
                (before.ArrestedAtUtc, before.ArrestedAtOffsetMinutes, before.TimeZoneId, before.ArrestedAtTimeUnknown),
                (after.ArrestedAtUtc, after.ArrestedAtOffsetMinutes, after.TimeZoneId, after.ArrestedAtTimeUnknown));
            var rm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == before.Id));
            Assert.Equal(
                (before.ArrestedAtUtc, before.ArrestedAtOffsetMinutes, before.TimeZoneId, before.ArrestedAtTimeUnknown),
                (rm.ArrestedAtUtc, rm.ArrestedAtOffsetMinutes, rm.TimeZoneId, rm.ArrestedAtTimeUnknown));
        }

        foreach (var before in citations)
        {
            var after = await CitationAsync(before.Id);
            Assert.Equal(
                (before.IssuedAtUtc, before.IssuedAtOffsetMinutes, before.TimeZoneId, before.CourtAppearanceTimeZoneId, before.IssuedAtTimeUnknown),
                (after.IssuedAtUtc, after.IssuedAtOffsetMinutes, after.TimeZoneId, after.CourtAppearanceTimeZoneId, after.IssuedAtTimeUnknown));
        }

        foreach (var before in incidents)
        {
            var after = await IncidentAsync(before.Id);
            Assert.Equal((before.OccurredOnOffsetMinutes, before.TimeZoneId), (after.OccurredOnOffsetMinutes, after.TimeZoneId));
        }

        // The values themselves, at the edges.
        Assert.True((await ArrestAsync(arrests[1].Id)).ArrestedAtTimeUnknown);
        Assert.Equal((short?)-360, (await ArrestAsync(arrests[2].Id)).ArrestedAtOffsetMinutes);
        Assert.Equal((short?)-300, (await CitationAsync(citations[0].Id)).IssuedAtOffsetMinutes);
        var offsets = new List<short?>();
        foreach (var incident in incidents)
            offsets.Add((await IncidentAsync(incident.Id)).OccurredOnOffsetMinutes);
        Assert.Equal(new short?[] { -300, -360, null }, offsets);
    }

    [Fact]
    public async Task Backfill_IsIdempotent()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        await ForgetRecordTimesAsync();

        var first = await BackfillAsync();
        var afterFirst = (await ArrestAsync(arrest.Id), await CitationAsync(citation.Id), await IncidentAsync(incident.Id));
        var second = await BackfillAsync();
        var afterSecond = (await ArrestAsync(arrest.Id), await CitationAsync(citation.Id), await IncidentAsync(incident.Id));

        Assert.Equal(6, first.Changed);
        Assert.Equal(0, second.Changed);
        Assert.Equal(afterFirst.Item1.ArrestedAtUtc, afterSecond.Item1.ArrestedAtUtc);
        Assert.Equal(afterFirst.Item1.ModifiedAt, afterSecond.Item1.ModifiedAt);
        Assert.Equal(afterFirst.Item2.IssuedAtUtc, afterSecond.Item2.IssuedAtUtc);
        Assert.Equal(afterFirst.Item3.OccurredOnOffsetMinutes, afterSecond.Item3.OccurredOnOffsetMinutes);
    }

    [Fact]
    public async Task Backfill_ReadsEachRowInItsAgencysCurrentZone()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        await ForgetRecordTimesAsync();
        await SetAgencyTimeZoneAsync("America/Phoenix");

        await BackfillAsync();

        arrest = await ArrestAsync(arrest.Id);
        incident = await IncidentAsync(incident.Id);
        Assert.Equal(("America/Phoenix", (short?)-420), (arrest.TimeZoneId, arrest.ArrestedAtOffsetMinutes));
        Assert.Equal(Utc(2025, 7, 4, 21, 30), DateTime.SpecifyKind(arrest.ArrestedAtUtc!.Value, DateTimeKind.Utc));
        Assert.Equal(("America/Phoenix", (short?)-420), (incident.TimeZoneId, incident.OccurredOnOffsetMinutes));
    }

    [Fact]
    public async Task Backfill_DoesNotTouchTheOldColumnsOrTheAuditStamps()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await ForgetRecordTimesAsync();
        var outboxBefore = await Query(db => db.OutboxMessages.CountAsync());

        await BackfillAsync();

        var after = await ArrestAsync(arrest.Id);
        Assert.Equal(arrest.ArrestedAt, after.ArrestedAt);
        Assert.Equal(arrest.ModifiedAt, after.ModifiedAt);
        Assert.Equal(arrest.ModifiedBy, after.ModifiedBy);
        Assert.Equal(outboxBefore, await Query(db => db.OutboxMessages.CountAsync()));
    }

    [Fact]
    public async Task Backfill_NeverThrows_WhenTheDatabaseCannotBeRead()
    {
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext, TestInfrastructure.SqliteTestAppDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        services.AddScoped<Modules.Records.Domain.Abstractions.ITenantProvider>(_ => new TestTenantProvider(Guid.NewGuid()));
        services.AddScoped<Modules.Records.Domain.DomainEvents.IDomainEventDispatcher, TestDomainEventDispatcher>();
        using var provider = services.BuildServiceProvider();   // no schema: every query fails
        var log = new ListLogger();

        await RecordTimeBackfill.RunAsync(provider, log);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("The app carries on"));
    }

    /// <summary>
    /// The backfill must not hold up startup (a large database would keep the app from answering /health and the
    /// deploy would roll back): the hosted service waits for the host to start, then fills the rows in the background.
    /// </summary>
    [Fact]
    public async Task BackfillService_RunsInTheBackground_OnlyOnceTheHostHasStarted()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await ForgetRecordTimesAsync();
        var lifetime = new TestLifetime();
        var log = new ListLogger();
        using var service = new RecordTimeBackfillService(Provider, lifetime, new TypedLogger<RecordTimeBackfillService>(log));

        await service.StartAsync(CancellationToken.None);   // returns at once, as the host's startup does
        Assert.NotNull(service.ExecuteTask);
        Assert.False(service.ExecuteTask!.IsCompleted);
        Assert.Null((await ArrestAsync(arrest.Id)).ArrestedAtUtc);

        lifetime.Start();
        await service.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(Utc(2025, 7, 4, 19, 30), AsUtc((await ArrestAsync(arrest.Id)).ArrestedAtUtc));
        Assert.NotNull((await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id))).ArrestedAtUtc);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task BackfillService_StoppedBeforeTheHostStarts_DoesNothing_AndLogsNoError()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await ForgetRecordTimesAsync();
        var log = new ListLogger();
        using var service = new RecordTimeBackfillService(Provider, new TestLifetime(), new TypedLogger<RecordTimeBackfillService>(log));

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.True(service.ExecuteTask!.IsCompleted);
        Assert.False(service.ExecuteTask.IsFaulted);
        Assert.Null((await ArrestAsync(arrest.Id)).ArrestedAtUtc);   // left for the next start
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Backfill_CancelledAtShutdown_LogsThatItStopped_NotAnError()
    {
        await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await ForgetRecordTimesAsync();
        var log = new ListLogger();

        await RecordTimeBackfill.RunAsync(Provider, log, new CancellationToken(canceled: true));

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("stopped at shutdown"));
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
    }

    /// <summary>
    /// A row whose own zone this host does not know is skipped and left empty, not read in its agency's zone: that
    /// would store an instant and offset computed in one zone beside the id of another.
    /// </summary>
    [Fact]
    public async Task Backfill_SkipsARowWhoseStoredZoneIsUnknownOnThisHost_AndLogsIt()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        var other = await CreateArrestAsync(Local(2025, 7, 5, 9, 0));
        await ForgetRecordTimesAsync();
        await SetAgencyTimeZoneAsync("America/Denver");
        var unknown = $"Nowhere/{Guid.NewGuid():N}";
        await Query(db => db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrest.Id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.TimeZoneId, unknown)));

        var result = await BackfillAsync();

        var after = await ArrestAsync(arrest.Id);
        Assert.Equal((unknown, (DateTime?)null, (short?)null), (after.TimeZoneId, after.ArrestedAtUtc, after.ArrestedAtOffsetMinutes));
        Assert.Equal((1, 1), (result.Arrests.Filled, result.Arrests.Failed));
        Assert.Equal("America/Denver", (await ArrestAsync(other.Id)).TimeZoneId);   // the rest carry on
        Assert.Contains(Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(unknown) && e.Message.Contains("not known"));
    }

    private static DateTime AsUtc(DateTime? value) => DateTime.SpecifyKind(value!.Value, DateTimeKind.Utc);

    private sealed class TestLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();
        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void Start() => _started.Cancel();
        public void StopApplication() { }
    }

    private sealed class TypedLogger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => inner.Log(logLevel, eventId, state, exception, formatter);
    }

    /// <summary>Empties the #134 columns, as on a row saved before step 2.</summary>
    private Task ForgetRecordTimesAsync() => Query(async db =>
    {
        await db.Arrests.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
            .SetProperty(a => a.ArrestedAtUtc, (DateTime?)null).SetProperty(a => a.ArrestedAtOffsetMinutes, (short?)null)
            .SetProperty(a => a.TimeZoneId, (string?)null).SetProperty(a => a.ArrestedAtTimeUnknown, false));
        await db.Citations.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
            .SetProperty(c => c.IssuedAtUtc, (DateTime?)null).SetProperty(c => c.IssuedAtOffsetMinutes, (short?)null)
            .SetProperty(c => c.TimeZoneId, (string?)null).SetProperty(c => c.CourtAppearanceTimeZoneId, (string?)null)
            .SetProperty(c => c.IssuedAtTimeUnknown, false));
        await db.Incidents.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
            .SetProperty(i => i.OccurredOnOffsetMinutes, (short?)null).SetProperty(i => i.TimeZoneId, (string?)null));
        await db.ArrestReadModels.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
            .SetProperty(a => a.ArrestedAtUtc, (DateTime?)null).SetProperty(a => a.ArrestedAtOffsetMinutes, (short?)null)
            .SetProperty(a => a.TimeZoneId, (string?)null).SetProperty(a => a.ArrestedAtTimeUnknown, false));
        await db.CitationReadModels.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
            .SetProperty(c => c.IssuedAtUtc, (DateTime?)null).SetProperty(c => c.IssuedAtOffsetMinutes, (short?)null)
            .SetProperty(c => c.TimeZoneId, (string?)null).SetProperty(c => c.CourtAppearanceTimeZoneId, (string?)null)
            .SetProperty(c => c.IssuedAtTimeUnknown, false));
        await db.IncidentReadModels.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
            .SetProperty(i => i.OccurredOnOffsetMinutes, (short?)null).SetProperty(i => i.TimeZoneId, (string?)null));
        return 0;
    });
}

/// <summary>
/// The SQLite migration that adds the #134 columns (production runs SQLite) applies over rows saved by the previous
/// image, leaves them empty for the backfill, and the backfill then fills them, storing an IANA zone even where the
/// agency's setting still holds a Windows id.
/// </summary>
public sealed class RecordTimeMigrationTests : IDisposable
{
    private const string Before = "20261125015633_AddChargeState";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public RecordTimeMigrationTests() => _connection.Open();

    [Fact]
    public async Task Migration_KeepsOldRows_AndTheBackfillFillsThem()
    {
        await using (var db = NewDb())
            await db.GetService<IMigrator>().MigrateAsync(Before);

        var arrestId = Guid.NewGuid();
        var citationId = Guid.NewGuid();
        var incidentId = Guid.NewGuid();
        Insert("AgencyConfigurations", new() { ["AgencyId"] = _agencyId, ["Key"] = "TimeZoneId", ["Value"] = "Central Standard Time" });
        Insert("Arrests", new() { ["Id"] = arrestId, ["AgencyId"] = _agencyId, ["RecordNumber"] = 10000, ["ArrestedAt"] = "2025-07-04 14:30:00" });
        Insert("ArrestReadModels", new() { ["Id"] = arrestId, ["AgencyId"] = _agencyId, ["RecordNumber"] = 10000, ["ArrestedAt"] = "2025-07-04 14:30:00" });
        Insert("Citations", new() { ["Id"] = citationId, ["AgencyId"] = _agencyId, ["RecordNumber"] = 10000, ["IssueDate"] = "2025-01-10 00:00:00" });
        Insert("CitationReadModels", new() { ["Id"] = citationId, ["AgencyId"] = _agencyId, ["RecordNumber"] = 10000, ["IssueDate"] = "2025-01-10 00:00:00" });
        Insert("Incidents", new() { ["Id"] = incidentId, ["AgencyId"] = _agencyId, ["RecordNumber"] = 10000, ["OccurredOn"] = "2025-01-15 16:00:00" });
        Insert("IncidentReadModels", new() { ["Id"] = incidentId, ["AgencyId"] = _agencyId, ["RecordNumber"] = 10000, ["OccurredOn"] = "2025-01-15 16:00:00" });

        await using (var db = NewDb())
            await db.GetService<IMigrator>().MigrateAsync();

        Assert.Null(Scalar("SELECT TimeZoneId FROM Arrests"));
        Assert.Equal(0L, Scalar("SELECT ArrestedAtTimeUnknown FROM Arrests"));
        Assert.Equal(0L, Scalar("SELECT IssuedAtTimeUnknown FROM CitationReadModels"));

        RecordTimeBackfillResult result;
        await using (var db = NewDb())
            result = await RecordTimeBackfill.RunAsync(db, new ListLogger(), RecordTimeBackfill.DefaultBatchSize);

        Assert.Equal(6, result.Changed);
        Assert.Equal(0, result.Failed);

        await using (var db = NewDb())
        {
            var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking().Where(a => a.Id == arrestId)
                .Select(a => new { a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId, a.ArrestedAtTimeUnknown }).SingleAsync();
            Assert.Equal(new DateTime(2025, 7, 4, 19, 30, 0), arrest.ArrestedAtUtc);
            Assert.Equal((short?)-300, arrest.ArrestedAtOffsetMinutes);
            Assert.Equal("America/Chicago", arrest.TimeZoneId);
            Assert.False(arrest.ArrestedAtTimeUnknown);

            var citation = await db.Citations.IgnoreQueryFilters().AsNoTracking().Where(c => c.Id == citationId)
                .Select(c => new { c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.TimeZoneId, c.CourtAppearanceTimeZoneId, c.IssuedAtTimeUnknown }).SingleAsync();
            Assert.Equal(new DateTime(2025, 1, 10, 6, 0, 0), citation.IssuedAtUtc);
            Assert.Equal((short?)-360, citation.IssuedAtOffsetMinutes);
            Assert.Equal(("America/Chicago", "America/Chicago"), (citation.TimeZoneId, citation.CourtAppearanceTimeZoneId));
            Assert.True(citation.IssuedAtTimeUnknown);

            var incident = await db.Incidents.IgnoreQueryFilters().AsNoTracking().Where(i => i.Id == incidentId)
                .Select(i => new { i.OccurredOnOffsetMinutes, i.TimeZoneId }).SingleAsync();
            Assert.Equal(((short?)-360, "America/Chicago"), (incident.OccurredOnOffsetMinutes, incident.TimeZoneId));
        }

        Assert.Equal("America/Chicago", Scalar("SELECT TimeZoneId FROM ArrestReadModels"));
        Assert.Equal(1L, Scalar("SELECT IssuedAtTimeUnknown FROM CitationReadModels"));
        Assert.Equal(-360L, Scalar("SELECT OccurredOnOffsetMinutes FROM IncidentReadModels"));
    }

    /// <summary>Inserts a row with raw SQL, as the schema stood before the migration, with type defaults for the rest.</summary>
    private void Insert(string table, Dictionary<string, object?> values)
    {
        values.TryAdd("Id", Guid.NewGuid());
        values.TryAdd("JurisdictionId", _jurisdictionId);

        using (var info = _connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table})";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                var (name, type, notNull, hasDefault) = (reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), !reader.IsDBNull(4));
                if (notNull && !hasDefault && !values.ContainsKey(name))
                    values[name] = type switch { "INTEGER" => 0, "BLOB" => Array.Empty<byte>(), _ => "" };
            }
        }

        using var insert = _connection.CreateCommand();
        insert.CommandText = $"INSERT INTO {table} ({string.Join(", ", values.Keys.Select(k => $"[{k}]"))}) " +
                             $"VALUES ({string.Join(", ", values.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var value in values.Values)
            insert.Parameters.AddWithValue($"$p{n++}", value switch
            {
                null => DBNull.Value,
                Guid g => g.ToString().ToUpperInvariant(), // EF Core's SQLite GUID format
                _ => value,
            });
        insert.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() is var value && value is DBNull ? null : value;
    }

    private AppDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>()
            .Options;
        return new AppDbContext(options, new TestTenantProvider(_jurisdictionId, _agencyId), new TestDomainEventDispatcher());
    }

    public void Dispose() => _connection.Dispose();
}

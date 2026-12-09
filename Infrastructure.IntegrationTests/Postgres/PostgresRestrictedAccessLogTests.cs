using Infrastructure.IntegrationTests.TestInfrastructure;
using System.Text.Json;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3, D22, on PostgreSQL, which production runs and the pipeline tests do not: every query the restricted-record
/// access log makes on an open (records by id and by number, cases, filings and release copies resolved to their record,
/// the restrictions and the user's grants) is translated and run. An open of a restricted record that could not be read
/// there would fail every open with 503, so each shape runs here once, with rows and without.
/// </summary>
public sealed class PostgresRestrictedAccessLogTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
    private readonly PostgresTestDatabase? _database;

    public PostgresRestrictedAccessLogTests()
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

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    private static readonly Guid Holder = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    /// <summary>A Juvenile incident of the test agency, stored with its restriction row; its id and number.</summary>
    private async Task<(Guid Id, long Number)> JuvenileIncidentAsync()
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = _numbers.Next("26-"), Description = "Restricted", LocalNum = string.Empty },
        });
        app.Incidents.Add(incident);
        await app.SaveChangesAsync();
        app.Set<RestrictedRecord>().Add(new RestrictedRecord(
            incident.Id, Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
        await app.SaveChangesAsync();
        return (incident.Id, incident.RecordNumber);
    }

    private RestrictedRecordAccessLog LogFor(Guid userId, Func<string, bool> holds, RecordingWriter writer) =>
        new(new Contexts(() => new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new TestDomainEventDispatcher(),
                recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, userId, holds)))),
            writer,
            new AuditReadCoalescer());

    private RestrictedAccessAttempt Attempt(Guid userId, AuditKind kind = AuditKind.View) =>
        new("GetIncidentByIdQuery", kind, Database.TenantId, Database.AgencyId, userId, AuditSources.Web, null, null, Guid.NewGuid());

    /// <summary>Every kind of subject the log resolves; those other than the incident name nothing stored, so their queries run empty.</summary>
    private static IReadOnlyList<AuditSubject> EveryShape(Guid incidentId, long incidentNumber) =>
    [
        AuditSubject.ById(AuditSubjects.Incident, incidentId),
        AuditSubject.ByNumber(AuditSubjects.Incident, incidentNumber),
        AuditSubject.ById(AuditSubjects.Arrest, Guid.NewGuid()),
        AuditSubject.ByNumber(AuditSubjects.Arrest, 987654321),
        AuditSubject.ById(AuditSubjects.Citation, Guid.NewGuid()),
        AuditSubject.ByNumber(AuditSubjects.Citation, 987654322),
        AuditSubject.ById(AuditSubjects.Case, Guid.NewGuid()),
        AuditSubject.ById(AuditSubjects.CaseFiling, Guid.NewGuid()),
        AuditSubject.ById(AuditSubjects.ReleaseCopy, Guid.NewGuid()),
    ];

    [PostgresFact]
    public async Task An_open_of_a_restricted_record_is_resolved_and_recorded_on_postgres()
    {
        var (incidentId, number) = await JuvenileIncidentAsync();
        var writer = new RecordingWriter();

        await LogFor(Holder, p => p is Permissions.IncidentRead or Permissions.RestrictedJuvenile, writer)
            .RecordOpenedAsync(Attempt(Holder, AuditKind.Print), EveryShape(incidentId, number), CancellationToken.None);

        var row = Assert.Single(writer.Entries);
        Assert.Equal(IRestrictedRecordAccessLog.Opened, row.EventType);
        Assert.Equal([new AuditSubject(AuditSubjects.Incident, incidentId, number)], row.Subjects);
        var qualifiedBy = JsonDocument.Parse(row.Payload).RootElement.GetProperty("Records")[0].GetProperty("QualifiedBy");
        Assert.Equal(Permissions.RestrictedJuvenile, qualifiedBy[0].GetString());
    }

    [PostgresFact]
    public async Task A_refused_attempt_is_recorded_on_postgres_and_a_grant_is_read_as_the_basis()
    {
        var (incidentId, number) = await JuvenileIncidentAsync();
        var writer = new RecordingWriter();
        var officer = LogFor(Officer, p => p is Permissions.IncidentRead, writer);

        // Decided after the answer (#505), with the permissions the request was checked with.
        var attempt = Attempt(Officer, AuditKind.Print);
        var check = RestrictedRefusalCheck.Create(DateTime.UtcNow, Database.TenantId, Database.AgencyId, Officer, attempt.RequestName,
            attempt.Kind, attempt.Source, null, null, attempt.CorrelationId, EveryShape(incidentId, number), [Permissions.IncidentRead]);
        var refused = await officer.DecideRefusalAsync(check, CancellationToken.None);
        Assert.NotNull(refused);
        Assert.Equal(IRestrictedRecordAccessLog.Refused, refused.EventType);
        Assert.Equal(AuditOutcomes.Denied, refused.Outcome);
        Assert.Equal(check.Id, refused.Id);
        Assert.Equal([new AuditSubject(AuditSubjects.Incident, incidentId, number)], refused.Subjects);

        // Once the officer takes part (a contributor grant), the record is theirs to open, and the row says why.
        await using (var app = Database.CreateAppContext())
        {
            app.Set<RecordAccessGrant>().Add(new RecordAccessGrant(
                Database.TenantId, Database.AgencyId, RestrictableRecordTypes.Incident, incidentId, Officer, RecordAccessReason.Contributor, DateTime.UtcNow));
            await app.SaveChangesAsync();
        }
        await officer.RecordOpenedAsync(Attempt(Officer, AuditKind.Print), [AuditSubject.ByNumber(AuditSubjects.Incident, number)], CancellationToken.None);
        var opened = writer.Entries[^1];
        Assert.Equal(IRestrictedRecordAccessLog.Opened, opened.EventType);
        var qualifiedBy = JsonDocument.Parse(opened.Payload).RootElement.GetProperty("Records")[0].GetProperty("QualifiedBy");
        Assert.Equal(nameof(RecordAccessReason.Contributor), qualifiedBy[0].GetString());
    }

    [PostgresFact]
    public async Task A_refused_attempts_check_is_saved_with_its_row_put_off_drained_and_deleted_on_postgres()
    {
        var (incidentId, number) = await JuvenileIncidentAsync();
        var fail = new FailSwitch();
        await using var services = new ServiceCollection()
            .AddScoped<IApplicationDbContextFactory>(_ => new Contexts(() => new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
                new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new TestDomainEventDispatcher())))
            .AddScoped<Modules.Records.Domain.Abstractions.ITenantProvider>(_ => new TestTenantProvider(Database.TenantId, Database.AgencyId))
            .AddScoped<IAuditWriter>(sp => new FailingRefused(
                new AppDbContextAuditWriter(new AuditDisplayNameCache(), sp.GetRequiredService<IServiceScopeFactory>()), fail))
            .AddScoped<IRestrictedRecordAccessLog>(sp => new RestrictedRecordAccessLog(
                sp.GetRequiredService<IApplicationDbContextFactory>(), sp.GetRequiredService<IAuditWriter>(), new AuditReadCoalescer()))
            .AddSingleton<RestrictedRefusalProcessor>()
            .BuildServiceProvider();

        // Two "not found" rows, each saved with its check: one naming the record alone, one naming two records (the writer's
        // transaction with its listed subjects).
        AuditAccessEntry NotFound(IReadOnlyList<AuditSubject> subjects) => new()
        {
            // Prints, each an act of its own, so neither row is coalesced into the other.
            Category = AuditCategories.Of(AuditKind.Print),
            ActionType = nameof(AuditKind.Print),
            EventType = "PrintIncidentReportCommand",
            RequestName = "PrintIncidentReportCommand",
            Outcome = AuditOutcomes.NotFound,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            AgencyId = Database.AgencyId,
            UserId = Officer,
            Source = AuditSources.Web,
            Message = "Not found.",
            Subjects = subjects,
            QueuesRefusalCheck = RestrictedRefusalCheck.Create(DateTime.UtcNow, Database.TenantId, Database.AgencyId, Officer,
                "PrintIncidentReportCommand", AuditKind.Print, AuditSources.Web, null, null, Guid.NewGuid(), subjects, [Permissions.IncidentRead]),
        };
        await using (var scope = services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
            await writer.WriteAsync(NotFound([AuditSubject.ById(AuditSubjects.Incident, incidentId)]), CancellationToken.None);
            await writer.WriteAsync(NotFound([AuditSubject.ByNumber(AuditSubjects.Incident, number), AuditSubject.ById(AuditSubjects.Arrest, Guid.NewGuid())]),
                CancellationToken.None);
        }
        await using (var app = Database.CreateAppContext())
            Assert.Equal(2, await app.RestrictedRefusalChecks.CountAsync());

        // A row that cannot be written: the check is kept and put off.
        var processor = services.GetRequiredService<RestrictedRefusalProcessor>();
        fail.On = true;
        Assert.Equal(0, await processor.DrainAsync(CancellationToken.None));
        await using (var app = Database.CreateAppContext())
        {
            var putOff = await app.RestrictedRefusalChecks.AsNoTracking().Where(c => c.Attempts == 1).SingleAsync();
            Assert.True(putOff.NextAttemptUtc > DateTime.UtcNow);
            await app.RestrictedRefusalChecks.ExecuteUpdateAsync(set => set.SetProperty(c => c.NextAttemptUtc, DateTime.UtcNow.AddSeconds(-1)));
        }

        fail.On = false;
        Assert.Equal(2, await processor.DrainAsync(CancellationToken.None));
        await using (var app = Database.CreateAppContext())
        {
            Assert.Empty(await app.RestrictedRefusalChecks.ToListAsync());
            var refused = await app.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.EventType == IRestrictedRecordAccessLog.Refused).ToListAsync();
            Assert.Equal(2, refused.Count);
            Assert.All(refused, r => Assert.Equal((incidentId, (long?)number), (r.AggregateId, r.RecordNumber)));
        }
    }

    private sealed class FailSwitch
    {
        public volatile bool On;
    }

    private sealed class FailingRefused(IAuditWriter inner, FailSwitch fail) : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            fail.On && entry.EventType == IRestrictedRecordAccessLog.Refused
                ? throw new InvalidOperationException("The audit store is unavailable.")
                : inner.WriteAsync(entry, cancellationToken);
    }

    private sealed class Contexts(Func<AppDbContext> create) : IApplicationDbContextFactory
    {
        public ApplicationDbContextLease Create() => new(create(), ownsContext: true);
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

    private sealed class RecordingWriter : IAuditWriter
    {
        public List<AuditAccessEntry> Entries { get; } = [];

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
